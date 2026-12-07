using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Logic;                           // LocalPlayer, Player, FarmTileId, Border
using Logic.Farm;                      // FarmTile, FarmData
using Logic.Definition;                // FarmItemDefinition
using UnityEngine;                     // Time

// FarmTogether2.AutoModRangeMod — widen tractor work and preview swaths.
// ==============================================================================
// WHAT IT DOES
//   The game rebuilds a small tractor footprint before previewing or starting work. This mod adds nearby
//   compatible tiles out to `AutoModeRange`. It covers automatic tractor work and the preview and work lists
//   used while the player drives a tractor manually.
//
// SAFETY
//   * Only acts during automatic tractor work or while the player is driving a vehicle. On-foot work is left
//     unchanged.
//   * Skips recycle passes (never widens a destructive operation).
//   * Tile/action gates: preview/update paths may include mixed farmable states so the swath stays visually
//     consistent, but StartWorking filters by the real WorkType before execution (for example crop planting
//     keeps only empty Plow tiles). Roads/buildings/water stay excluded; animal fields remain workable.
//   * Respects fences as hard barriers: a tile is added only when BOTH straight L-routes from the tractor's
//     centre tile (row-then-column AND column-then-row) are fence-free (FarmData.HasFence). Requiring
//     both routes stops the swath from leaking diagonally AROUND the open END of a fence — a plain
//     connectivity flood-fill would walk past a wall's endpoint and re-enter the far side.
//   * Touches no money/fuel/anti-cheat path. AutoModeRange is clamped; range 0 or Enabled=false returns
//     without changing the work list.
//   * Also patches StartWorking(List<FarmTile>) as a final catch-all, because the post-harvest auto-continue
//     path can reach the actual work start with a freshly-built vanilla-sized list.

namespace FarmTogether2.AutoModRangeMod
{
    [BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
    public class Plugin : BasePlugin
    {
        internal static new ManualLogSource Log = null!;

        internal static ConfigEntry<bool> Enabled = null!;
        internal static ConfigEntry<int> AutoModeRange = null!;
        internal static ConfigEntry<bool> SameTypeOnly = null!;
        internal static ConfigEntry<bool> DebugLog = null!;
        internal static ConfigEntry<KeyCode> ToggleKey = null!;
        internal static ConfigEntry<KeyCode> RangeUpKey = null!;
        internal static ConfigEntry<KeyCode> RangeDownKey = null!;
        internal static ConfigEntry<bool> ShowPopup = null!;

        internal const int MinRange = 0;   // 0 = vanilla (no widening)
        internal const int MaxRange = 4;   // 4 = 9x9; keeps per-frame work bounded

        private readonly Harmony _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
        private static readonly SingleInstanceLease<Plugin> InstanceLease = new SingleInstanceLease<Plugin>();
        private MethodBase[] _resolvedTargets = Array.Empty<MethodBase>();
        private HotkeyBehaviour? _hotkeyBehaviour;

        private const float RecentFieldTileTtlSeconds = 45f;
        private static readonly RuntimePatchActivation<MethodBase> PatchActivation = new RuntimePatchActivation<MethodBase>();
        private static readonly IntervalGate SwathSuccessLogGate = new IntervalGate();
        private static readonly IntervalGate SwathErrorLogGate = new IntervalGate();
        private static readonly IntervalGate RecentCacheErrorLogGate = new IntervalGate();
        private static readonly CompatibilityFailurePolicy WorkStateFailures = new CompatibilityFailurePolicy();
        private static readonly CompatibilityFailurePolicy TileCompatibilityFailures = new CompatibilityFailurePolicy();
        private static readonly FarmScopedRecentTileCache RecentFieldTiles =
            new FarmScopedRecentTileCache(RecentFieldTileTtlSeconds, 5f);
        // Border enum: Top=0 (edge toward +Y), Right=1 (+X), Bottom=2 (-Y), Left=3 (-X).

        public override void Load()
        {
            ManualLogSource instanceLog = base.Log;
            if (!InstanceLease.TryAcquire(this))
            {
                instanceLog.LogError("[autorange] A plugin instance already owns the runtime; duplicate Load was rejected before state changes.");
                return;
            }

            Log = instanceLog;
            try
            {
                LoadOwnedInstance();
            }
            catch (Exception failure)
            {
                FailUnexpectedLoad(failure);
            }
        }

        private void LoadOwnedInstance()
        {
            PatchActivation.Deactivate();
            RecentFieldTiles.Clear();

            try
            {
                RuntimeCompatibilityResult compatibility = RuntimeCompatibility.VerifyCurrentGame(
                    Paths.GameRootPath,
                    Paths.GameDataPath);

                if (!compatibility.IsCompatible)
                {
                    Log.LogWarning(
                        $"[autorange] Runtime fingerprint diagnostic: {compatibility.Message}. " +
                        $"Expected Steam build {RuntimeCompatibility.SupportedSteamBuild}; continuing with API-level activation.");
                }
                else
                {
                    Log.LogInfo($"[autorange] Runtime compatibility check passed: {compatibility.Message}.");
                }
            }
            catch (Exception failure)
            {
                Log.LogWarning(
                    $"[autorange] Runtime fingerprint diagnostic was unavailable: " +
                    $"{failure.GetType().Name}: {failure.Message}. Continuing with API-level activation.");
            }
            Enabled = Config.Bind("General", "Enabled", true,
                "Master switch for the wider auto-tractor swath.");
            AutoModeRange = Config.Bind("Range", "AutoModeRange", 1,
                $"How many tiles to each side the auto-tractor also works (swath half-width), respecting " +
                $"fences and roads. Clamped {MinRange}..{MaxRange}. 0 = vanilla (1-tile line). " +
                $"1 = up to 3 wide, 2 = up to 5 wide, 3 = up to 7 wide, 4 = up to 9 wide.");
            SameTypeOnly = Config.Bind("Range", "SameTypeOnly", false,
                "FALSE (default) = widen onto every workable tile in range (grass, crops, fruit trees, harvested " +
                "land — consistently wide everywhere). TRUE = only widen onto tiles of the SAME kind the tractor " +
                "is on, so harvesting/planting never tills the grass beside a field (narrower near grass, no " +
                "surprise tilling cost).");
            DebugLog = Config.Bind("Debug", "DebugLog", false,
                "Log how many tiles were added to the swath each auto-tractor frame (throttled). Off by default.");
            ToggleKey = Config.Bind("Hotkeys", "ToggleKey", KeyCode.F10,
                "Turn the wider auto-tractor swath on/off while playing.");
            RangeUpKey = Config.Bind("Hotkeys", "RangeUpKey", KeyCode.Period,
                $"Increase AutoModeRange by 1 (clamped {MinRange}..{MaxRange}). Default '.'");
            RangeDownKey = Config.Bind("Hotkeys", "RangeDownKey", KeyCode.Comma,
                $"Decrease AutoModeRange by 1 (clamped {MinRange}..{MaxRange}). Default ','");
            ShowPopup = Config.Bind("General", "ShowPopup", true,
                "Briefly show an on-screen message when you toggle or change the range with a hotkey.");

            AutoModeRange.Value = ClampRange(AutoModeRange.Value);

            if (!TryActivateRuntimePatches())
            {
                if (_resolvedTargets.Length == 0)
                    InstanceLease.Release(this);
                return;
            }

            try
            {
                _hotkeyBehaviour = AddComponent<HotkeyBehaviour>();
                _hotkeyBehaviour.enabled = true;
                Log.LogInfo($"Plugin {MyPluginInfo.PLUGIN_NAME} v{MyPluginInfo.PLUGIN_VERSION} loaded! " +
                            $"Auto-tractor swath: Enabled={Enabled.Value}, range={AutoModeRange.Value} ({RangeDesc(AutoModeRange.Value)}). " +
                            $"Keys: Toggle={ToggleKey.Value}, RangeUp={RangeUpKey.Value}, RangeDown={RangeDownKey.Value}.");
            }
            catch (Exception failure)
            {
                PatchActivation.Deactivate();
                RecentFieldTiles.Clear();
                bool componentClean = DestroyHotkeyComponent();
                PatchCleanupResult<MethodBase> cleanup = CleanupResolvedPatches(out int targetCount);
                Log.LogError(
                    $"[autorange] Hotkey component creation failed; runtime callbacks were disabled: " +
                    $"{failure.GetType().Name}: {failure.Message}.");
                LogCleanupResult("component-creation cleanup", targetCount, cleanup);
                if (componentClean && cleanup.IsClean)
                    InstanceLease.Release(this);
            }
        }

        public override bool Unload()
        {
            if (!InstanceLease.IsOwnedBy(this)) return true;

            PatchActivation.Deactivate();
            RecentFieldTiles.Clear();

            bool componentClean = DestroyHotkeyComponent();
            PatchCleanupResult<MethodBase> cleanup = CleanupResolvedPatches(out int targetCount);
            if (!cleanup.IsClean)
                LogCleanupResult("plugin-unload cleanup", targetCount, cleanup);
            bool clean = componentClean && cleanup.IsClean;
            if (clean)
                InstanceLease.Release(this);
            return clean;
        }

        internal static bool RuntimeActive => PatchActivation.IsActive;

        internal static int ClampRange(int v) => v < MinRange ? MinRange : (v > MaxRange ? MaxRange : v);

        // Human-readable size for the popup/log: range 1 -> "3x3", range 2 -> "5x5", range 0 -> vanilla.
        internal static string RangeDesc(int r) => r <= 0 ? "off / vanilla" : $"{2 * r + 1}x{2 * r + 1}";

        private bool TryActivateRuntimePatches()
        {
            var resolved = new List<ResolvedPatch>();
            var cleanupTargets = new List<MethodBase>();
            var resolutionFailures = new List<string>();

            ResolvePatch(
                "LocalPlayer.UpdateFarmTiles postfix",
                () => AccessTools.Method(typeof(LocalPlayer), "UpdateFarmTiles"),
                typeof(UpdateFarmTiles_Patch),
                nameof(UpdateFarmTiles_Patch.Postfix),
                PatchKind.Postfix,
                resolved,
                cleanupTargets,
                resolutionFailures);
            ResolvePatch(
                "LocalPlayer.ReDoAutoTractor prefix",
                () => AccessTools.Method(typeof(LocalPlayer), "ReDoAutoTractor"),
                typeof(ReDoAutoTractor_Patch),
                nameof(ReDoAutoTractor_Patch.Prefix),
                PatchKind.Prefix,
                resolved,
                cleanupTargets,
                resolutionFailures);
            ResolvePatch(
                "LocalPlayer.StartWorking(list) prefix",
                () => AccessTools.Method(
                    typeof(LocalPlayer),
                    "StartWorking",
                    new[] { typeof(WorkType), typeof(Il2CppSystem.Collections.Generic.List<FarmTile>), typeof(FarmItemDefinition) }),
                typeof(StartWorking_Patch),
                nameof(StartWorking_Patch.PrefixList),
                PatchKind.Prefix,
                resolved,
                cleanupTargets,
                resolutionFailures);
            ResolvePatch(
                "LocalPlayer.StartWorking(list, rotation) prefix",
                () => AccessTools.Method(
                    typeof(LocalPlayer),
                    "StartWorking",
                    new[] { typeof(WorkType), typeof(Il2CppSystem.Collections.Generic.List<FarmTile>), typeof(int), typeof(FarmItemDefinition) }),
                typeof(StartWorking_Patch),
                nameof(StartWorking_Patch.PrefixListWithRotation),
                PatchKind.Prefix,
                resolved,
                cleanupTargets,
                resolutionFailures);
            ResolvePatch(
                "FarmData.ClearCurrentFarm postfix",
                () => AccessTools.Method(typeof(FarmData), nameof(FarmData.ClearCurrentFarm), Type.EmptyTypes),
                typeof(ClearCurrentFarm_Patch),
                nameof(ClearCurrentFarm_Patch.Postfix),
                PatchKind.Postfix,
                resolved,
                cleanupTargets,
                resolutionFailures);
            ResolvePatch(
                "SelectedTilesTractorWork.Apply prefix",
                () => ResolveMethodByTypeName("SelectedTilesTractorWork", "Apply"),
                typeof(SelectedTilesTractorWork_Patch),
                nameof(SelectedTilesTractorWork_Patch.ApplyPrefix),
                PatchKind.Prefix,
                resolved,
                cleanupTargets,
                resolutionFailures);
            ResolvePatch(
                "SelectedTilesTractorWork.Check prefix",
                () => ResolveMethodByTypeName("SelectedTilesTractorWork", "Check"),
                typeof(SelectedTilesTractorWork_Patch),
                nameof(SelectedTilesTractorWork_Patch.CheckPrefix),
                PatchKind.Prefix,
                resolved,
                cleanupTargets,
                resolutionFailures);

            _resolvedTargets = cleanupTargets.ToArray();

            if (resolutionFailures.Count > 0)
            {
                PatchCleanupResult<MethodBase> cleanup = PatchOwnerCleanup.Cleanup(
                    cleanupTargets,
                    RemoveHarmonyOwner,
                    HasHarmonyOwner);
                Log.LogError("[autorange] Patch resolution failed before any patch was applied. Runtime callbacks remain inactive.");
                for (int i = 0; i < resolutionFailures.Count; i++)
                    Log.LogError($"[autorange] Resolution failure: {resolutionFailures[i]}");
                LogCleanupResult("resolution-failure cleanup", cleanupTargets.Count, cleanup);
                if (cleanup.IsClean)
                    _resolvedTargets = Array.Empty<MethodBase>();
                return false;
            }

            var steps = new Action[resolved.Count];
            var targets = new MethodBase[resolved.Count];
            for (int i = 0; i < resolved.Count; i++)
            {
                ResolvedPatch patch = resolved[i];
                steps[i] = () => ApplyResolvedPatch(patch);
                targets[i] = patch.Target;
            }

            PatchActivationResult<MethodBase> result = PatchActivation.TryActivate(
                steps,
                targets,
                RemoveHarmonyOwner,
                HasHarmonyOwner);
            if (!result.IsActive)
            {
                LogActivationFailure(result, targets.Length);
                if (result.Cleanup.IsClean)
                    _resolvedTargets = Array.Empty<MethodBase>();
                return false;
            }

            for (int i = 0; i < resolved.Count; i++)
                Log.LogInfo($"[autorange] Verified Harmony owner for {resolved[i].Label}.");
            return true;
        }

        private PatchCleanupResult<MethodBase> CleanupResolvedPatches(out int targetCount)
        {
            PatchActivation.Deactivate();
            MethodBase[] targets = _resolvedTargets;
            targetCount = targets.Length;
            PatchCleanupResult<MethodBase> cleanup = PatchOwnerCleanup.Cleanup(
                targets,
                RemoveHarmonyOwner,
                HasHarmonyOwner);
            if (cleanup.IsClean)
                _resolvedTargets = Array.Empty<MethodBase>();
            return cleanup;
        }

        private bool DestroyHotkeyComponent()
        {
            HotkeyBehaviour? component = _hotkeyBehaviour;
            Exception? failure = ManagedComponentCleanup.DeactivateAndDestroy(
                component,
                static value => value == null,
                static value => value.enabled = false,
                static value => UnityEngine.Object.Destroy(value));
            if (failure == null)
            {
                _hotkeyBehaviour = null;
                return true;
            }

            Log.LogError(
                $"[autorange] Hotkey component cleanup failed and can be retried: " +
                $"{failure.GetType().Name}: {failure.Message}.");
            return false;
        }

        private void FailUnexpectedLoad(Exception failure)
        {
            PatchActivation.Deactivate();
            RecentFieldTiles.Clear();
            bool componentClean = DestroyHotkeyComponent();
            PatchCleanupResult<MethodBase> cleanup = CleanupResolvedPatches(out int targetCount);
            Log.LogError(
                $"[autorange] Load failed and runtime state was disabled: " +
                $"{failure.GetType().Name}: {failure.Message}.");
            if (!cleanup.IsClean)
                LogCleanupResult("unexpected-load cleanup", targetCount, cleanup);
            if (componentClean && cleanup.IsClean)
                InstanceLease.Release(this);
        }

        internal static void RegisterHotkeyBehaviour(HotkeyBehaviour component)
        {
            if (component == null) throw new ArgumentNullException(nameof(component));
            component.enabled = false;
            Plugin? owner = InstanceLease.GetOwner();
            if (owner == null)
            {
                UnityEngine.Object.Destroy(component);
                return;
            }

            HotkeyBehaviour? existing = owner._hotkeyBehaviour;
            if (!ReferenceEquals(existing, null) && !ReferenceEquals(existing, component))
            {
                UnityEngine.Object.Destroy(component);
                return;
            }
            owner._hotkeyBehaviour = component;
        }

        private static MethodInfo? ResolveMethodByTypeName(string targetTypeName, string methodName)
        {
            Type? targetType = AccessTools.TypeByName(targetTypeName);
            return targetType == null ? null : AccessTools.Method(targetType, methodName);
        }

        private static void ResolvePatch(
            string label,
            Func<MethodInfo?> resolveTarget,
            Type patchType,
            string patchMethodName,
            PatchKind kind,
            List<ResolvedPatch> resolved,
            List<MethodBase> cleanupTargets,
            List<string> failures)
        {
            MethodInfo? target = null;
            MethodInfo? patchMethod = null;
            try
            {
                target = resolveTarget();
                if (target == null)
                    failures.Add($"{label}: target MethodInfo was not found");
                else if (!cleanupTargets.Contains(target))
                    cleanupTargets.Add(target);
            }
            catch (Exception failure)
            {
                failures.Add($"{label}: target resolution threw {failure.GetType().Name}: {failure.Message}");
            }

            try
            {
                patchMethod = AccessTools.Method(patchType, patchMethodName);
                if (patchMethod == null)
                    failures.Add($"{label}: patch MethodInfo {patchType.FullName}.{patchMethodName} was not found");
            }
            catch (Exception failure)
            {
                failures.Add($"{label}: patch resolution threw {failure.GetType().Name}: {failure.Message}");
            }

            if (target != null && patchMethod != null)
                resolved.Add(new ResolvedPatch(label, target, patchMethod, kind));
        }

        private void ApplyResolvedPatch(ResolvedPatch patch)
        {
            var harmonyMethod = new HarmonyMethod(patch.PatchMethod);
            if (patch.Kind == PatchKind.Prefix)
            {
                _harmony.Patch(patch.Target, prefix: harmonyMethod);
                return;
            }

            _harmony.Patch(patch.Target, postfix: harmonyMethod);
        }

        private void RemoveHarmonyOwner(MethodBase target)
        {
            _harmony.Unpatch(target, HarmonyPatchType.All, MyPluginInfo.PLUGIN_GUID);
        }

        private static bool HasHarmonyOwner(MethodBase target)
        {
            Patches? patchInfo = Harmony.GetPatchInfo(target);
            return patchInfo != null && patchInfo.Owners.Contains(MyPluginInfo.PLUGIN_GUID);
        }

        private static void LogActivationFailure(PatchActivationResult<MethodBase> result, int targetCount)
        {
            string failure = result.Failure == null
                ? "none"
                : $"{result.Failure.GetType().Name}: {result.Failure.Message}";
            Log.LogError(
                $"[autorange] Harmony activation stopped during {result.Stage}; failure={failure}. " +
                "Runtime callbacks remain inactive.");

            for (int i = 0; i < result.MissingOwners.Count; i++)
                Log.LogError($"[autorange] Owner verification missing: {DescribeTarget(result.MissingOwners[i])}.");
            for (int i = 0; i < result.OwnershipInspectionFailures.Count; i++)
            {
                PatchCleanupFailure<MethodBase> inspection = result.OwnershipInspectionFailures[i];
                Log.LogError(
                    $"[autorange] Owner verification failed for {DescribeTarget(inspection.Target)}: " +
                    $"{inspection.Failure.GetType().Name}: {inspection.Failure.Message}");
            }

            LogCleanupResult("activation-failure cleanup", targetCount, result.Cleanup);
        }

        private static void LogCleanupResult(
            string context,
            int targetCount,
            PatchCleanupResult<MethodBase> cleanup)
        {
            if (cleanup.IsClean)
            {
                Log.LogWarning(
                    $"[autorange] {context}: verified this plugin GUID is absent from all {targetCount} resolved targets.");
                return;
            }

            Log.LogError(
                $"[autorange] {context}: cleanup could not be verified; " +
                $"residualOwners={cleanup.ResidualTargets.Count}, cleanupOrInspectionFailures={cleanup.Failures.Count}.");
            for (int i = 0; i < cleanup.ResidualTargets.Count; i++)
                Log.LogError($"[autorange] Residual owner may remain on {DescribeTarget(cleanup.ResidualTargets[i])}.");
            for (int i = 0; i < cleanup.Failures.Count; i++)
            {
                PatchCleanupFailure<MethodBase> cleanupFailure = cleanup.Failures[i];
                Log.LogError(
                    $"[autorange] Cleanup/inspection failed for {DescribeTarget(cleanupFailure.Target)}: " +
                    $"{cleanupFailure.Failure.GetType().Name}: {cleanupFailure.Failure.Message}");
            }
        }

        private static string DescribeTarget(MethodBase target)
        {
            string typeName = target.DeclaringType?.FullName ?? "<unknown type>";
            return $"{typeName}.{target.Name}";
        }

        private enum PatchKind
        {
            Prefix,
            Postfix,
        }

        private readonly struct ResolvedPatch
        {
            internal ResolvedPatch(string label, MethodInfo target, MethodInfo patchMethod, PatchKind kind)
            {
                Label = label;
                Target = target;
                PatchMethod = patchMethod;
                Kind = kind;
            }

            internal string Label { get; }
            internal MethodInfo Target { get; }
            internal MethodInfo PatchMethod { get; }
            internal PatchKind Kind { get; }
        }

        internal static bool ShouldWidenWorkType(WorkType workType)
        {
            switch (workType)
            {
                case WorkType.Plow:
                case WorkType.Place:
                case WorkType.Refill:
                case WorkType.Harvest:
                case WorkType.Harvest_Replant:
                    return true;
                default:
                    return false;
            }
        }

        // Grows the work list to a fence/road-clipped square tractor swath. `range` is the half-width in both axes:
        // range=2 means at most 5x5; range=4 means at most 9x9.
        // UpdateFarmTiles passes the game's MoveOrRecycleMode through. Ordinary work is
        // Logic.Farm.FarmTile.MoveOrRecycleMode.None, a queued move is
        // Logic.Farm.FarmTile.MoveOrRecycleMode.Enqueue, and a move is
        // Logic.Farm.FarmTile.MoveOrRecycleMode.Move. Recycle stays the separate isRecycle flag.
        internal static void WidenSwath(LocalPlayer player, Il2CppSystem.Collections.Generic.List<FarmTile> tileList,
                                        Logic.Farm.FarmTile.MoveOrRecycleMode forMoveOrRecycle, bool isRecycle, bool extendedCompat,
                                        FarmItemDefinition workItemOverride = null,
                                        WorkType? workTypeOverride = null,
                                        string source = null)
        {
            int originalTileCount = -1;
            try
            {
                if (!RuntimeActive) return;
                if (!Enabled.Value || tileList == null) return;
                if (isRecycle) return;                                      // never widen a recycle pass
                if (player == null) return;
                // Apply to the tractor — auto-tractor (State==AutoTractor) OR manual driving (UsingVehicle).
                // On foot, UsingVehicle is false and State!=AutoTractor, so single-tile foot work is untouched.
                // MANUAL MUST be included: the dashed work-area indicator is drawn during MANUAL driving by
                // SelectedTilesTractorWork.Apply (disasm 0x717600 -> get_ContextualTiles 0x7176B6), which
                // builds the dashes from ContextualTiles. If WidenSwath bails here for manual, that list is
                // never widened and the indicator collapses to 1x1 even though it's the right widen target.
                bool autoTractor = player.State == Player.PlayerState.AutoTractor;
                bool manualTractor = player.UsingVehicle && !autoTractor;
                if (!autoTractor && !manualTractor) return;
                int range = ClampRange(AutoModeRange.Value);
                if (range <= 0) return;                                     // vanilla no-op

                FarmData farm = FarmData.CurrentFarm;
                if (farm == null) return;
                long farmIdentity = farm.Pointer.ToInt64();

                // The current work item/tool (selected crop/plow/etc.), via Player.WorkState.WorkItemDefinition.
                // Used below to defer to the game's OWN per-tile compatibility rule. Guarded: null on any hiccup.
                FarmItemDefinition workItem = workItemOverride;
                if (workItem == null)
                {
                    try
                    {
                        var ws = player.WorkState;
                        if (ws != null) workItem = ws.WorkItemDefinition;
                    }
                    catch (Exception e)
                    {
                        RejectCompatibilityFailure(
                            WorkStateFailures,
                            e,
                            "current work item lookup failed; swath widening skipped");
                        return;
                    }
                }

                int baseCount = tileList.Count;
                if (baseCount <= 0) return;
                originalTileCount = baseCount;
                WorkType? effectiveWorkType = workTypeOverride;
                string actionSource = workTypeOverride.HasValue ? "explicit" : "open";
                InferredTileFilter inferredFilter = InferredTileFilter.None;
                if (!effectiveWorkType.HasValue &&
                    TryInferWorkTypeFromBaseTiles(farmIdentity, tileList, baseCount, out WorkType inferredWorkType,
                                                  out string inferredSource, out InferredTileFilter tileFilter))
                {
                    effectiveWorkType = inferredWorkType;
                    actionSource = inferredSource;
                    inferredFilter = tileFilter;
                }
                int actionRejects = 0;
                // Do NOT remove action-invalid tiles from the base footprint. The game built this
                // footprint and already validated it for the action; deleting from it makes the worked
                // area SMALLER than vanilla — and on the early-return paths below it would leave the real
                // game list permanently shrunk. effectiveWorkType/inferredFilter are used ONLY to gate the
                // tiles we ADD, never to shrink the vanilla footprint.

                // SUPERSET OF VANILLA: we KEEP every tile the game put in the list (the vanilla footprint) and
                // only ADD neighbours. The added neighbours are bounded to a SINGLE (2*range+1) x (2*range+1)
                // square anchored on the CENTRE tile (the tractor's tile) — so `range` bounds the ADDED margin
                // around the centre (range=2 adds out to ±2), NOT the total worked area. The worked area is
                // therefore (vanilla footprint) ∪ (in-square neighbours), and is never smaller than vanilla.
                // (We do NOT prune base tiles back to the square: the auto-tractor's footprint is projected
                // FORWARD of the tractor tile, so pruning to a tractor-centred square deleted the forward
                // footprint and shifted the swath backward — that was the bug FIX removed.)
                //
                // Growth stays bounded WITHOUT pruning: `seen` (built below from the current list) blocks
                // re-adding a tile already present, so re-running WidenSwath on the same list adds nothing new;
                // and the game rebuilds/clears the list every frame (workableTiles) or per work-session
                // (workTiles), so neighbours never accumulate across frames.
                //
                // CLIPPED by fences: a tile is added only when BOTH straight L-routes from the centre
                // (row-then-column AND column-then-row) are fence-free — treats a fence line as a hard barrier the
                // swath cannot wrap around (incl. around a wall's open endpoint). TILE-TYPE GATE: a neighbour is
                // added only if its TileState is farm-workable (grass/tilled/gravel/flower/animal — see IsWorkableState), so the
                // swath never drives onto a building/road/water tile, but it does NOT have to match the centre
                // tile's state. (Matching the centre made the range collapse while plowing — centre = freshly
                // tilled, surrounding grass rejected; the user wants the configured range on EVERY action.) Plus
                // the game's own IsVehicleCompatible backstop on each ADDED tile.
                SwathShape shape = BuildSwathShape(range);
                int xRange = shape.ForwardIsX ? shape.ForwardRange : shape.SideRange;
                int yRange = shape.ForwardIsX ? shape.SideRange : shape.ForwardRange;
                int swathCapacity = SwathCapacity.Calculate(baseCount, xRange, yRange);
                var seen = new HashSet<int>(swathCapacity);
                var pendingRecentFields = new RecentTileWriteBatch(swathCapacity);
                int minX = int.MaxValue, maxX = int.MinValue, minY = int.MaxValue, maxY = int.MinValue;
                int sc = 0;
                FarmTile anyBase = null;
                for (int i = 0; i < baseCount; i++)
                {
                    FarmTile bt = tileList[i];
                    if (bt == null) continue;
                    FarmTileId bid = bt.TileId;
                    seen.Add(Key(bid._TileX, bid._TileY));
                    if (IsCacheableRecentFieldTile(bt))
                        pendingRecentFields.Stage(Key(bid._TileX, bid._TileY));
                    if (bid._TileX < minX) minX = bid._TileX;
                    if (bid._TileX > maxX) maxX = bid._TileX;
                    if (bid._TileY < minY) minY = bid._TileY;
                    if (bid._TileY > maxY) maxY = bid._TileY;
                    anyBase = bt;
                    sc++;
                }
                if (sc == 0) return;
                // Anchor on the tractor/player's current tile. Using the vanilla footprint's bounding-box centre
                // can drift when the game supplies an asymmetric footprint (for example 6 tiles), making the same
                // 5x5 square look too large because most of it is shifted ahead/sideways from the tractor.
                string centerSource = "player";
                if (!TryGetPlayerCenterTile(player, farm, out short cx, out short cy, out FarmTile centerTile))
                {
                    centerSource = "footprint";
                    cx = (short)((minX + maxX) / 2);
                    cy = (short)((minY + maxY) / 2);
                    var centerId = new FarmTileId(cx, cy);
                    centerTile = centerId.IsValid ? farm.GetTile(centerId) : null;
                    if (centerTile == null)
                    {
                        centerSource = "base";
                        centerTile = anyBase;
                        FarmTileId b0 = anyBase.TileId;
                        cx = b0._TileX;
                        cy = b0._TileY;
                    }
                }
                FarmTileState centerState = centerTile.TileState;
                if (!IsWorkableState(centerState)) return;   // tractor isn't on workable farmland → don't widen
                // Keep EVERY vanilla base tile (worked area must stay a SUPERSET of vanilla). The old
                // PruneExistingTiles deleted base tiles that fell outside the player-centred square — for
                // the auto-tractor the vanilla footprint is projected FORWARD of the body tile, so its
                // forward tiles were >range from the centre and got dropped, shifting the swath backward
                // and making it narrower than vanilla. `seen` was already built above from the full base
                // footprint, so the add-loop only ADDS new in-square neighbours and never re-adds a base
                // tile; it is idempotent across the multiple widen entry points because a re-run finds
                // every square neighbour already present in `seen`.
                int added = 0;
                int vehicleRejects = 0;
                var hist = DebugLog.Value ? new Dictionary<string, int>() : null;   // diagnostic: neighbour composition
                for (int dx = -xRange; dx <= xRange; dx++)
                {
                    for (int dy = -yRange; dy <= yRange; dy++)
                    {
                        if (dx == 0 && dy == 0) continue;
                        if (!IsInsideSwath(dx, dy, shape)) continue;
                        int nx = cx + dx, ny = cy + dy;
                        if (nx < short.MinValue || nx > short.MaxValue || ny < short.MinValue || ny > short.MaxValue) continue;
                        int nkey = Key((short)nx, (short)ny);
                        if (seen.Contains(nkey)) continue;                  // already in the list (incl. base tiles)
                        if (!FenceClear(farm, cx, cy, dx, dy)) continue;       // fences: strict — never wrap a wall's open end
                        if (!BarrierRoutable(farm, cx, cy, dx, dy)) continue;  // barrier tiles: routable — go around a solid obstacle ahead

                        var nid = new FarmTileId((short)nx, (short)ny);
                        if (!nid.IsValid) continue;
                        FarmTile nt = farm.GetTile(nid);
                        if (nt == null) continue;
                        if (hist != null)   // DIAGNOSTIC: record EVERY in-swath neighbour's real type, pre-filter
                        {
                            string hk = $"{nt.TileState}/{nt.FloorType}/{(nt.IsEmptyContents ? "E" : "C")}";
                            hist.TryGetValue(hk, out int hc); hist[hk] = hc + 1;
                        }
                        if (!IsWorkableState(nt.TileState)) continue;        // buildings/water/roads excluded
                        if (effectiveWorkType.HasValue &&
                            !IsActionCandidate(farmIdentity, nt, effectiveWorkType.Value, workItem, inferredFilter))
                        {
                            actionRejects++;
                            continue;
                        }
                        // DEFAULT: take every workable tile in range → consistently wide everywhere (grass, crops,
                        // harvested land, fruit trees). OPT-IN SameTypeOnly keeps the swath to the centre tile's
                        // kind (on bare ground also allows tilled), so harvesting/planting won't till the grass
                        // beside a field — at the cost of a narrower swath where types are mixed.
                        if (SameTypeOnly.Value)
                        {
                            if (centerState == FarmTileState.Empty)
                            {
                                if (nt.TileState != FarmTileState.Empty && nt.TileState != FarmTileState.Plow) continue;
                            }
                            else if (nt.TileState != centerState) continue;
                        }
                        if (workItem != null)
                        {
                            bool compat;
                            try { compat = centerTile.IsVehicleCompatible(nt, workItem, forMoveOrRecycle, extendedCompat); }
                            catch (Exception e)
                            {
                                FarmTileId rejectedId = nt.TileId;
                                compat = RejectCompatibilityFailure(
                                    TileCompatibilityFailures,
                                    e,
                                    $"vehicle compatibility check failed at {rejectedId._TileX},{rejectedId._TileY}; tile rejected");
                            }
                            if (!compat) { vehicleRejects++; continue; }
                        }

                        tileList.Add(nt);
                        seen.Add(nkey);
                        if (IsCacheableRecentFieldTile(nt))
                            pendingRecentFields.Stage(nkey);
                        added++;
                    }
                }

                if (DebugLog.Value && SwathSuccessLogGate.ShouldPass(Time.realtimeSinceStartup, 0.5f))
                {
                    string h = "";
                    if (hist != null) foreach (var kv in hist) h += kv.Key + ":" + kv.Value + " ";
                    string src = string.IsNullOrEmpty(source) ? "?" : source;
                    string work = effectiveWorkType.HasValue ? effectiveWorkType.Value.ToString() : "-";
                    Log.LogInfo($"[autorange] {src} swath: work={work}/{actionSource} filter={inferredFilter} base={baseCount} center={centerState}/{centerTile.FloorType}@{cx},{cy}/{centerSource} +added={added} (actionReject={actionRejects}, vehReject={vehicleRejects}) -> worked={tileList.Count} range={range} shape={shape.Description} | nbrs[ {h}]");
                }

                if (pendingRecentFields.Count > 0)
                {
                    try
                    {
                        pendingRecentFields.CommitTo(RecentFieldTiles, farmIdentity, Time.realtimeSinceStartup);
                    }
                    catch (Exception cacheFailure)
                    {
                        if (RecentCacheErrorLogGate.ShouldPass(Time.realtimeSinceStartup, 5f))
                        {
                            Log.LogWarning(
                                $"[autorange] Recent-field cache update failed after the swath succeeded: " +
                                $"{cacheFailure.GetType().Name}: {cacheFailure.Message}");
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Exception failure = e;
                if (originalTileCount >= 0 && tileList != null)
                {
                    failure = AppendOnlyTransaction.RollbackOrCombine(
                        e,
                        originalTileCount,
                        () => tileList.Count,
                        index => tileList.RemoveAt(index));
                }

                if (SwathErrorLogGate.ShouldPass(Time.realtimeSinceStartup, 5f))
                {
                    string rollbackState = ReferenceEquals(failure, e)
                        ? "appended tiles rolled back; vanilla swath restored"
                        : "rollback also failed; work list may be partially widened";
                    Log.LogWarning($"[autorange] WidenSwath failed ({rollbackState}): {failure}");
                }
            }
        }

        private static int Key(short x, short y) => ((x & 0xFFFF) << 16) | (y & 0xFFFF);

        private static bool RejectCompatibilityFailure(
            CompatibilityFailurePolicy policy,
            Exception failure,
            string context)
        {
            bool result = policy.RejectAfterException(
                Time.realtimeSinceStartup,
                warningIntervalSeconds: 5f,
                out bool shouldWarn);
            if (shouldWarn)
                Log.LogWarning($"[autorange] {context}: {failure.GetType().Name}: {failure.Message}");
            return result;
        }

        private readonly struct SwathShape
        {
            internal readonly bool ForwardIsX;
            internal readonly int SideRange;
            internal readonly int ForwardRange;

            internal SwathShape(bool forwardIsX, int sideRange, int forwardRange)
            {
                ForwardIsX = forwardIsX;
                SideRange = sideRange;
                ForwardRange = forwardRange;
            }

            internal string Description
                => ForwardIsX
                    ? $"{ForwardRange * 2 + 1}x{SideRange * 2 + 1}"
                    : $"{SideRange * 2 + 1}x{ForwardRange * 2 + 1}";
        }

        private enum InferredTileFilter
        {
            None,
            ContentOrField,
            FieldOnly,
        }

        private static SwathShape BuildSwathShape(int range)
        {
            return new SwathShape(false, range, range);
        }

        private static bool TryGetPlayerCenterTile(LocalPlayer player, FarmData farm,
                                                   out short cx, out short cy, out FarmTile centerTile)
        {
            cx = 0;
            cy = 0;
            centerTile = null;

            try
            {
                FarmTileId id = player.CurrentTileId;
                if (id.IsValid)
                {
                    FarmTile tile = farm.GetTile(id);
                    if (tile != null && IsWorkableState(tile.TileState))
                    {
                        cx = id._TileX;
                        cy = id._TileY;
                        centerTile = tile;
                        return true;
                    }
                }
            }
            catch { }

            try
            {
                FarmTile tile = player.CurrentTile;
                if (tile != null && IsWorkableState(tile.TileState))
                {
                    FarmTileId id = tile.TileId;
                    cx = id._TileX;
                    cy = id._TileY;
                    centerTile = tile;
                    return true;
                }
            }
            catch { }

            return false;
        }

        private static bool IsInsideSwath(int dx, int dy, SwathShape shape)
        {
            int forward = shape.ForwardIsX ? dx : dy;
            int side = shape.ForwardIsX ? dy : dx;
            return Math.Abs(forward) <= shape.ForwardRange && Math.Abs(side) <= shape.SideRange;
        }

        private static bool TryInferWorkTypeFromBaseTiles(long farmIdentity,
                                                          Il2CppSystem.Collections.Generic.List<FarmTile> tileList,
                                                          int baseCount,
                                                          out WorkType workType,
                                                          out string source,
                                                          out InferredTileFilter filter)
        {
            workType = default;
            source = "";
            filter = InferredTileFilter.None;
            int contentTiles = 0;
            int emptyFieldTiles = 0;
            int recentEmptyFieldTiles = 0;
            int count = Math.Min(baseCount, tileList.Count);
            for (int i = 0; i < count; i++)
            {
                FarmTile tile = tileList[i];
                if (IsContentWorkTile(tile)) contentTiles++;
                if (IsEmptyFieldTile(tile)) emptyFieldTiles++;
                if (IsRecentEmptyFieldTile(farmIdentity, tile)) recentEmptyFieldTiles++;
            }

            if (contentTiles > 0)
            {
                workType = WorkType.Harvest;
                source = $"contents:{contentTiles},field:{emptyFieldTiles},recent:{recentEmptyFieldTiles}";
                filter = InferredTileFilter.ContentOrField;
                return true;
            }

            if (emptyFieldTiles > 0 || recentEmptyFieldTiles > 0)
            {
                workType = WorkType.Harvest;
                source = $"field:{emptyFieldTiles},recent:{recentEmptyFieldTiles}";
                filter = InferredTileFilter.FieldOnly;
                return true;
            }

            return false;
        }

        private static bool IsContentWorkTile(FarmTile tile)
        {
            return tile != null && !tile.IsEmptyContents && IsWorkableState(tile.TileState);
        }

        private static bool IsEmptyFieldTile(FarmTile tile)
        {
            return tile != null &&
                   tile.IsEmptyContents &&
                   (tile.TileState == FarmTileState.Plow || tile.TileState == FarmTileState.Gravel);
        }

        private static bool IsFieldFamilyTile(long farmIdentity, FarmTile tile)
        {
            return IsContentWorkTile(tile) || IsEmptyFieldTile(tile) || IsRecentEmptyFieldTile(farmIdentity, tile);
        }

        private static bool IsRecentEmptyFieldTile(long farmIdentity, FarmTile tile)
        {
            return tile != null &&
                   tile.IsEmptyContents &&
                   tile.TileState == FarmTileState.Empty &&
                   IsRecentlyFieldTile(farmIdentity, tile);
        }

        private static bool IsCacheableRecentFieldTile(FarmTile tile)
        {
            return IsContentWorkTile(tile) || IsEmptyFieldTile(tile);
        }

        private static bool IsRecentlyFieldTile(long farmIdentity, FarmTile tile)
        {
            FarmTileId id = tile.TileId;
            int key = Key(id._TileX, id._TileY);
            return RecentFieldTiles.IsRecent(farmIdentity, key, Time.realtimeSinceStartup);
        }

        internal static void RetargetAutoTractorContinuation(LocalPlayer player,
                                                             Il2CppSystem.Collections.Generic.List<FarmTile> tileList,
                                                             ref FarmTileId tileId,
                                                             string source)
        {
            try
            {
                if (!RuntimeActive) return;
                if (!Enabled.Value || player == null || tileList == null || tileList.Count <= 0) return;

                FarmData farm = FarmData.CurrentFarm;
                if (farm == null) return;
                long farmIdentity = farm.Pointer.ToInt64();

                FarmTile currentTarget = null;
                if (tileId.IsValid) currentTarget = farm.GetTile(tileId);
                if (IsAutoContinueTargetTile(farmIdentity, currentTarget)) return;

                short cx = 0, cy = 0;
                if (!TryGetPlayerCenterTile(player, farm, out cx, out cy, out _))
                {
                    if (tileId.IsValid)
                    {
                        cx = tileId._TileX;
                        cy = tileId._TileY;
                    }
                }

                FarmTile best = null;
                int bestDistance = int.MaxValue;
                for (int i = 0; i < tileList.Count; i++)
                {
                    FarmTile tile = tileList[i];
                    if (!IsAutoContinueTargetTile(farmIdentity, tile)) continue;

                    FarmTileId id = tile.TileId;
                    int distance = Math.Abs(id._TileX - cx) + Math.Abs(id._TileY - cy);
                    if (best != null && distance >= bestDistance) continue;

                    best = tile;
                    bestDistance = distance;
                }

                if (best == null) return;

                FarmTileId oldId = tileId;
                tileId = best.TileId;
                if (DebugLog.Value)
                {
                    Log.LogInfo($"[autorange] {source} retarget: {oldId._TileX},{oldId._TileY} -> {tileId._TileX},{tileId._TileY} ({best.TileState}/{best.FloorType}/{(best.IsEmptyContents ? "E" : "C")})");
                }
            }
            catch (Exception e)
            {
                if (DebugLog.Value)
                    Log.LogWarning($"[autorange] {source} retarget failed: {e.GetType().Name}: {e.Message}");
            }
        }

        internal static void ClearRecentFieldTiles()
        {
            RecentFieldTiles.Clear();
        }

        private static bool IsAutoContinueTargetTile(long farmIdentity, FarmTile tile)
        {
            return tile != null &&
                   tile.IsEmptyContents &&
                   (IsEmptyFieldTile(tile) || IsRecentEmptyFieldTile(farmIdentity, tile));
        }

        // (Former PruneExistingTiles / RemoveActionInvalidTiles removed: they deleted vanilla base tiles
        //  that fell outside the player-centred square, dropping the auto-tractor's forward footprint and
        //  shifting the swath backward. WidenSwath now keeps every base tile and only ADDS neighbours.)

        private static bool IsActionCandidate(long farmIdentity, FarmTile tile, WorkType workType, FarmItemDefinition workItem,
                                              InferredTileFilter inferredFilter)
        {
            if (inferredFilter == InferredTileFilter.ContentOrField ||
                inferredFilter == InferredTileFilter.FieldOnly)
            {
                return IsFieldFamilyTile(farmIdentity, tile);
            }

            return IsActionCandidate(tile, workType, workItem);
        }

        private static bool IsActionCandidate(FarmTile tile, WorkType workType, FarmItemDefinition workItem)
        {
            if (tile == null) return false;
            switch (workType)
            {
                case WorkType.Place:
                    if (workItem is CropDefinition)
                        return tile.TileState == FarmTileState.Plow && tile.IsEmptyContents;
                    if (workItem is FlowerDefinition)
                        return tile.IsEmptyContents && (tile.TileState == FarmTileState.Empty || tile.TileState == FarmTileState.Flower);
                    if (workItem is TreeDefinition)
                        return tile.IsEmptyContents && (tile.TileState == FarmTileState.Empty || tile.TileState == FarmTileState.Tree);
                    return IsWorkableState(tile.TileState);

                case WorkType.Plow:
                    return tile.TileState == FarmTileState.Empty || tile.TileState == FarmTileState.Gravel;

                case WorkType.Harvest:
                case WorkType.Harvest_Replant:
                case WorkType.Refill:
                    return !tile.IsEmptyContents;

                default:
                    return true;
            }
        }

        // A tile the auto-tractor may work: bare ground/grass (Empty, plowable), tilled/crop soil (Plow),
        // gravel/dry harvested ground (Gravel; FarmTile.CanPlow accepts it), a flower bed (Flower), animal fields
        // (Animal), or fruit trees (Tree). Excludes Building / Water / Road so the swath never drives onto a
        // building/road, etc.
        // NOT matched against the centre tile's state — that
        // made the swath shrink while plowing (centre = freshly-tilled Plow, surrounding grass = Empty, so the
        // grass got rejected and the range collapsed toward vanilla's footprint). The user wants the configured
        // range applied to EVERY action (plow included), grass worked regardless — this whitelist does that
        // while still protecting trees/buildings.
        private static bool IsWorkableState(FarmTileState s)
            => s == FarmTileState.Empty || s == FarmTileState.Plow || s == FarmTileState.Gravel ||
               s == FarmTileState.Flower || s == FarmTileState.Animal || s == FarmTileState.Tree;

        // Roads/buildings/water are hard swath barriers, not just invalid target tiles. Without this,
        // a valid field tile on the other side of a road can still be added because the target itself
        // is workable. Treating barriers as path blockers keeps planting/harvesting on the current side.
        private static bool IsSwathBarrierTile(FarmData farm, FarmTileId id)
        {
            if (!id.IsValid) return true;
            FarmTile tile = farm.GetTile(id);
            if (tile == null) return true;

            FarmTileState state = tile.TileState;
            return state == FarmTileState.Road ||
                   state == FarmTileState.Building ||
                   state == FarmTileState.Water;
        }

        // Walk |dx| tiles in X from (x0,y). Returns false if a step leaves valid tiles, or — when the
        // matching flag is set — steps onto a BARRIER tile (checkBarrier) or crosses a FENCE (checkFence).
        // Fence edges are checked from BOTH sides (FarmData stores a fence on only ONE side of a physical
        // edge, FarmFence[,,]), which closed a far-corner leak. Splitting barrier vs fence lets the caller
        // treat them differently (see FenceClear = strict, BarrierRoutable = lenient).
        private static bool HRun(FarmData farm, int x0, int y, int dx, bool checkBarrier, bool checkFence)
        {
            int step = dx > 0 ? 1 : -1;
            Border fwd = dx > 0 ? Border.Right : Border.Left;
            Border back = dx > 0 ? Border.Left : Border.Right;
            for (int i = 0; i != dx; i += step)
            {
                var c = new FarmTileId((short)(x0 + i), (short)y);
                var n = new FarmTileId((short)(x0 + i + step), (short)y);
                if (!c.IsValid || !n.IsValid) return false;
                if (checkBarrier && IsSwathBarrierTile(farm, n)) return false;
                if (checkFence && (farm.HasFence(c, fwd) || farm.HasFence(n, back))) return false;
            }
            return true;
        }

        // Walk |dy| tiles in Y from (x,y0). See HRun.
        private static bool VRun(FarmData farm, int x, int y0, int dy, bool checkBarrier, bool checkFence)
        {
            int step = dy > 0 ? 1 : -1;
            Border fwd = dy > 0 ? Border.Top : Border.Bottom;
            Border back = dy > 0 ? Border.Bottom : Border.Top;
            for (int i = 0; i != dy; i += step)
            {
                var c = new FarmTileId((short)x, (short)(y0 + i));
                var n = new FarmTileId((short)x, (short)(y0 + i + step));
                if (!c.IsValid || !n.IsValid) return false;
                if (checkBarrier && IsSwathBarrierTile(farm, n)) return false;
                if (checkFence && (farm.HasFence(c, fwd) || farm.HasFence(n, back))) return false;
            }
            return true;
        }

        // FENCES are STRICT: keep a tile only when BOTH straight L-routes (row-then-column AND
        // column-then-row) are fence-free, so the swath can never wrap around the OPEN END of a wall
        // (the user's earlier "leaks across a fence endpoint" report). Validity (off-grid) also blocks
        // a run, so this never reaches past the actual farm edge.
        private static bool FenceClear(FarmData farm, short sx, short sy, int dx, int dy)
            => (HRun(farm, sx, sy, dx, false, true) && VRun(farm, sx + dx, sy, dy, false, true))
            && (VRun(farm, sx, sy, dy, false, true) && HRun(farm, sx, sy + dy, dx, false, true));

        // BARRIER TILES (road/water/building/off-farm) only need to be ROUTED AROUND: keep a tile if
        // EITHER L-route avoids barriers. So a solid obstacle directly ahead no longer clips the clear
        // tiles beside/around it — e.g. forward row "0 0 1 1 0" from a tractor at the centre keeps all
        // three 0s (reachable by going sideways first, then forward), instead of dropping them because the
        // straight-ahead column hits the 1s. (Fences stay strict via FenceClear, so this does NOT reopen
        // the wall-endpoint wrap.)
        private static bool BarrierRoutable(FarmData farm, short sx, short sy, int dx, int dy)
            => (HRun(farm, sx, sy, dx, true, false) && VRun(farm, sx + dx, sy, dy, true, false))
            || (VRun(farm, sx, sy, dy, true, false) && HRun(farm, sx, sy + dy, dx, true, false));
    }

    internal static class UpdateFarmTiles_Patch
    {
        internal static void Postfix(LocalPlayer __instance, Il2CppSystem.Collections.Generic.List<FarmTile> __0,
                                     Logic.Farm.FarmTile.MoveOrRecycleMode __1, bool __2, bool __3)
        {
            if (!Plugin.RuntimeActive) return;
            Plugin.WidenSwath(__instance, __0, __1, __2, __3, null, null, nameof(UpdateFarmTiles_Patch));
        }
    }

    internal static class ReDoAutoTractor_Patch
    {
        internal static void Prefix(LocalPlayer __instance, ref FarmTileId __0,
                                    Il2CppSystem.Collections.Generic.List<FarmTile> __1)
        {
            if (!Plugin.RuntimeActive) return;
            // The auto-tractor reuses the just-finished work list after harvest to trigger the next action.
            // That list bypasses UpdateFarmTiles, so widen it here before FarmContextualAction consumes it.
            Plugin.WidenSwath(__instance, __1, Logic.Farm.FarmTile.MoveOrRecycleMode.None, false, false, null, null, nameof(ReDoAutoTractor_Patch));
            Plugin.RetargetAutoTractorContinuation(__instance, __1, ref __0, nameof(ReDoAutoTractor_Patch));
        }
    }

    internal static class StartWorking_Patch
    {
        internal static void PrefixList(LocalPlayer __instance, WorkType __0,
                                        Il2CppSystem.Collections.Generic.List<FarmTile> __1,
                                        FarmItemDefinition __2)
        {
            if (!Plugin.RuntimeActive) return;
            // Final catch-all for paths that rebuild a vanilla work list after UpdateFarmTiles,
            // notably post-harvest auto-continue on empty plowed ground.
            Widen(__instance, __0, __1, __2, "StartWorking:list");
        }

        internal static void PrefixListWithRotation(LocalPlayer __instance, WorkType __0,
                                                    Il2CppSystem.Collections.Generic.List<FarmTile> __1,
                                                    int __2, FarmItemDefinition __3)
        {
            if (!Plugin.RuntimeActive) return;
            // Same catch-all for the rotation-bearing overload used by most tractor work.
            Widen(__instance, __0, __1, __3, "StartWorking:list+rotation");
        }

        private static void Widen(LocalPlayer player, WorkType workType,
                                  Il2CppSystem.Collections.Generic.List<FarmTile> tiles,
                                  FarmItemDefinition definition, string source)
        {
            if (!Plugin.RuntimeActive) return;
            if (!Plugin.ShouldWidenWorkType(workType)) return;
            Plugin.WidenSwath(player, tiles, Logic.Farm.FarmTile.MoveOrRecycleMode.None, false, false, definition, workType, source);
        }
    }

    internal static class SelectedTilesTractorWork_Patch
    {
        internal static void ApplyPrefix(LocalPlayer __1)
        {
            if (!Plugin.RuntimeActive) return;
            Widen(__1, nameof(ApplyPrefix));
        }

        internal static void CheckPrefix(LocalPlayer __1)
        {
            if (!Plugin.RuntimeActive) return;
            Widen(__1, nameof(CheckPrefix));
        }

        private static void Widen(LocalPlayer player, string source)
        {
            if (player == null) return;
            try
            {
                Plugin.WidenSwath(player, player.ContextualTiles, Logic.Farm.FarmTile.MoveOrRecycleMode.None, false, false, null, null, source);
            }
            catch (Exception error)
            {
                Plugin.Log.LogWarning(
                    $"[autorange] {source} ContextualTiles lookup failed; preview widening skipped: " +
                    $"{error.GetType().Name}: {error.Message}");
            }
        }
    }

    internal static class ClearCurrentFarm_Patch
    {
        internal static void Postfix()
        {
            if (!Plugin.RuntimeActive) return;
            Plugin.ClearRecentFieldTiles();
        }
    }

    // Hotkeys: toggle the swath on/off and bump AutoModeRange up/down while playing, with a brief on-screen
    // popup. Same IL2CPP MonoBehaviour pattern as the other mods. OnGUI uses only the safe IMGUI subset
    // (GUI.Label + GUIStyle, no GUI.DrawTexture) and is wrapped in try/catch so a build that can't unstrip
    // IMGUI just loses the popup — the hotkeys still work.
    public class HotkeyBehaviour : MonoBehaviour
    {
        public HotkeyBehaviour(System.IntPtr ptr) : base(ptr) { }

        private float _popupUntil;
        private string _popupText = "";
        // Latch so a build where IMGUI can't be unstripped stops re-entering the throwing GUI path every
        // frame and warns once (matches QoLMod / FarmhandSpeedMod / AutoSellMod).
        private static bool _guiUnsupported;

        private void Awake()
        {
            Plugin.RegisterHotkeyBehaviour(this);
        }

        private void Update()
        {
            if (!Plugin.RuntimeActive) return;
            if (Input.GetKeyDown(Plugin.ToggleKey.Value))
            {
                bool now = !Plugin.Enabled.Value;
                Plugin.Enabled.Value = now;
                Popup(now ? $"Auto-Range: ON  ({Plugin.RangeDesc(Plugin.AutoModeRange.Value)})" : "Auto-Range: OFF");
            }
            if (Input.GetKeyDown(Plugin.RangeUpKey.Value)) AdjustRange(+1);
            if (Input.GetKeyDown(Plugin.RangeDownKey.Value)) AdjustRange(-1);
        }

        private void AdjustRange(int delta)
        {
            int v = Plugin.ClampRange(Plugin.AutoModeRange.Value + delta);
            Plugin.AutoModeRange.Value = v;
            string note = !Plugin.Enabled.Value ? $"  (off — press {Plugin.ToggleKey.Value})" : "";
            Popup($"Auto-Range = {v}  ({Plugin.RangeDesc(v)}){note}");
        }

        private void Popup(string text)
        {
            _popupText = text;
            _popupUntil = Time.realtimeSinceStartup + 2f;
            Plugin.Log.LogInfo($"[autorange] {text}");
        }

        private void OnGUI()
        {
            if (!Plugin.RuntimeActive) return;
            if (!Plugin.ShowPopup.Value) return;
            if (Time.realtimeSinceStartup > _popupUntil) return;
            if (_guiUnsupported) return;
            try
            {
                var style = new GUIStyle(GUI.skin.label) { fontSize = 22, fontStyle = FontStyle.Bold };
                style.normal.textColor = Color.black;                       // shadow
                GUI.Label(new Rect(22f, 52f, 900f, 40f), _popupText, style);
                style.normal.textColor = new Color(0.55f, 1f, 0.65f, 1f);   // green-ish foreground
                GUI.Label(new Rect(20f, 50f, 900f, 40f), _popupText, style);
            }
            catch (System.Exception e)
            {
                // IMGUI not unstrippable on this build — disable the popup for the session (no per-frame
                // spam); the hotkeys still work. Set ShowPopup=false to silence permanently.
                _guiUnsupported = true;
                Plugin.Log.LogWarning($"[autorange] Popup disabled this session: IMGUI unavailable " +
                                      $"({e.GetType().Name}: {e.Message}).");
            }
        }
    }
}
