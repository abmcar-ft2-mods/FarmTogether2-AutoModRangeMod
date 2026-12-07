#requires -Version 7.0
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$plugin = Get-Content -Raw -LiteralPath (Join-Path $root 'src/FarmTogether2.AutoModRangeMod/Plugin.cs')
$safety = Get-Content -Raw -LiteralPath (Join-Path $root 'src/FarmTogether2.AutoModRangeMod/AutoModRangeSafety.cs')
$compatibility = Get-Content -Raw -LiteralPath (Join-Path $root 'src/FarmTogether2.AutoModRangeMod/RuntimeCompatibility.cs')
$compatibilityTests = Get-Content -Raw -LiteralPath (Join-Path $root 'tests/FarmTogether2.AutoModRangeMod.Tests/RuntimeCompatibilityTests.cs')
$componentCleanupTests = Get-Content -Raw -LiteralPath (Join-Path $root 'tests/FarmTogether2.AutoModRangeMod.Tests/ManagedComponentCleanupTests.cs')
$benchmark = Get-Content -Raw -LiteralPath (Join-Path $root 'tests/FarmTogether2.AutoModRangeMod.Tests/SwathHashSetBenchmarkTests.cs')
$readme = Get-Content -Raw -LiteralPath (Join-Path $root 'README.md')
$installReadme = Get-Content -Raw -LiteralPath (Join-Path $root 'packaging/README_安装说明.txt')
$changelog = Get-Content -Raw -LiteralPath (Join-Path $root 'CHANGELOG.md')
$manifest = Get-Content -Raw -LiteralPath (Join-Path $root 'mod.json') | ConvertFrom-Json
$required = @(
    'bool autoTractor = player\.State == Player\.PlayerState\.AutoTractor;',
    'bool manualTractor = player\.UsingVehicle && !autoTractor;',
    'if \(!autoTractor && !manualTractor\) return;',
    'if \(isRecycle\) return;',
    'FenceClear\(',
    'BarrierRoutable\(',
    'nameof\(ReDoAutoTractor_Patch\)',
    'WorkStateFailures',
    'TileCompatibilityFailures',
    'policy\.RejectAfterException',
    'AppendOnlyTransaction\.RollbackOrCombine',
    'RuntimePatchActivation<MethodBase>',
    'PatchActivation\.TryActivate',
    '_harmony\.Unpatch\(target, HarmonyPatchType\.All, MyPluginInfo\.PLUGIN_GUID\)',
    'Harmony\.GetPatchInfo\(target\)',
    'patchInfo\.Owners\.Contains\(MyPluginInfo\.PLUGIN_GUID\)',
    'SwathSuccessLogGate\.ShouldPass',
    'SwathErrorLogGate\.ShouldPass',
    'farm\.Pointer\.ToInt64\(\)',
    'RecentFieldTiles\.IsRecent',
    'new RecentTileWriteBatch',
    'pendingRecentFields\.CommitTo\(RecentFieldTiles',
    'nameof\(FarmData\.ClearCurrentFarm\)',
    'class ClearCurrentFarm_Patch',
    'Plugin\.ClearRecentFieldTiles\(\)',
    'RecentFieldTiles\.Clear\(\)',
    'int swathCapacity = SwathCapacity\.Calculate',
    'new HashSet<int>\(swathCapacity\)',
    'public override bool Unload\(\)',
    '_hotkeyBehaviour = AddComponent<HotkeyBehaviour>\(\)',
    'ManagedComponentCleanup\.DeactivateAndDestroy\(',
    'static value => value == null',
    'UnityEngine\.Object\.Destroy\(value\)',
    'CleanupResolvedPatches\(',
    'SingleInstanceLease<Plugin>',
    'InstanceLease\.TryAcquire\(this\)',
    'if \(!InstanceLease\.IsOwnedBy\(this\)\) return true;',
    'RegisterHotkeyBehaviour\(this\)'
)

foreach ($pattern in $required) {
    if ($plugin -notmatch $pattern) {
        throw "Missing guard contract: $pattern"
    }
}

$compatibilityContracts = @(
    'SupportedSteamBuild = "26706497"',
    '59e12cfc960591d0636584f77d2d3befa14f26a394628a16f8b117f186fa2df5',
    '74c9138f2a21928f0ebb20eb61fc3ea9bb7b7e5a70867af0e58cbd970294788c',
    'Path\.Combine\(gameRootPath, "GameAssembly\.dll"\)',
    'Path\.Combine\(gameDataPath, "il2cpp_data", "Metadata", "global-metadata\.dat"\)',
    'RuntimeCompatibilityResult Evaluate\(',
    'BinaryFingerprintStatus\.Missing',
    'BinaryFingerprintStatus\.ReadFailure',
    'File\.OpenRead\(path\)',
    'SHA256\.Create\(\)'
)
foreach ($pattern in $compatibilityContracts) {
    if ($compatibility -notmatch $pattern) {
        throw "Missing runtime fingerprint contract: $pattern"
    }
}

$loadStart = $plugin.IndexOf('public override void Load()')
$loadEnd = $plugin.IndexOf('internal static bool RuntimeActive', $loadStart)
if ($loadStart -lt 0 -or $loadEnd -le $loadStart) {
    throw 'Could not isolate Plugin.Load.'
}
$loadBody = $plugin.Substring($loadStart, $loadEnd - $loadStart)
$leaseAcquire = $loadBody.IndexOf('InstanceLease.TryAcquire(this)')
$staticLogWrite = $loadBody.IndexOf('Log = instanceLog;')
if ($leaseAcquire -lt 0 -or $staticLogWrite -le $leaseAcquire) {
    throw 'Plugin.Load must acquire the instance lease before publishing the process-wide Log.'
}
$beforeLeaseAcquire = $loadBody.Substring(0, $leaseAcquire)
if ($beforeLeaseAcquire -match '(?m)^\s*Log\s*=') {
    throw 'Plugin.Load must not write the process-wide Log before lease acquisition succeeds.'
}
$duplicateLoadBranch = [regex]::Match(
    $loadBody,
    'if \(!InstanceLease\.TryAcquire\(this\)\)\s*\{(?<body>[\s\S]*?)\n\s*\}',
    [System.Text.RegularExpressions.RegexOptions]::CultureInvariant)
if (-not $duplicateLoadBranch.Success -or
    $duplicateLoadBranch.Groups['body'].Value -notmatch 'instanceLog\.LogError' -or
    $duplicateLoadBranch.Groups['body'].Value -match '(?m)(?<!instance)Log\.') {
    throw 'Duplicate Load rejection must log through its own instance logger without replacing process-wide Log.'
}

$deactivateRuntime = $loadBody.IndexOf('PatchActivation.Deactivate();')
$compatibilityCheck = $loadBody.IndexOf('RuntimeCompatibility.VerifyCurrentGame(')
$activatePatches = $loadBody.IndexOf('TryActivateRuntimePatches()')
if ($deactivateRuntime -lt 0 -or $compatibilityCheck -le $deactivateRuntime -or $activatePatches -le $compatibilityCheck) {
    throw 'Plugin.Load must deactivate runtime callbacks, verify both binary fingerprints, then enter Harmony activation.'
}
$incompatibleBranch = [regex]::Match(
    $loadBody,
    'if \(!compatibility\.IsCompatible\)\s*\{(?<body>[\s\S]*?)\n\s*\}\s*else',
    [System.Text.RegularExpressions.RegexOptions]::CultureInvariant)
if (-not $incompatibleBranch.Success -or
    $incompatibleBranch.Index -le $compatibilityCheck -or
    $incompatibleBranch.Index + $incompatibleBranch.Length -ge $activatePatches -or
    $incompatibleBranch.Groups['body'].Value -notmatch 'Log\.LogWarning' -or
    $incompatibleBranch.Groups['body'].Value -match '\breturn;') {
    throw 'A runtime fingerprint mismatch must warn without blocking Harmony activation.'
}
$beforeCompatibility = $loadBody.Substring(0, $compatibilityCheck)
if ($beforeCompatibility -match '_harmony\.(Patch|Unpatch)' -or
    $beforeCompatibility -match 'PatchOwnerCleanup\.Cleanup' -or
    $beforeCompatibility -match 'PatchActivation\.TryActivate' -or
    $beforeCompatibility -match 'TryActivateRuntimePatches\(\)') {
    throw 'Harmony cleanup or apply must not run before the binary fingerprint check.'
}
$afterCompatibilityBeforeActivation = $loadBody.Substring(
    $compatibilityCheck,
    $activatePatches - $compatibilityCheck)
if ($afterCompatibilityBeforeActivation -match '_harmony\.(Patch|Unpatch)' -or
    $afterCompatibilityBeforeActivation -match 'PatchOwnerCleanup\.Cleanup' -or
    $afterCompatibilityBeforeActivation -match 'PatchActivation\.TryActivate' -or
    $afterCompatibilityBeforeActivation -match 'ApplyResolvedPatch\(' -or
    $afterCompatibilityBeforeActivation -match 'RemoveHarmonyOwner\(') {
    throw 'Harmony cleanup or apply must not run between the binary fingerprint check and guarded activation.'
}

$componentAdd = $loadBody.IndexOf('_hotkeyBehaviour = AddComponent<HotkeyBehaviour>();')
$unloadStart = $loadBody.IndexOf('public override bool Unload()', $componentAdd)
if ($componentAdd -lt 0 -or $unloadStart -le $componentAdd) {
    throw 'Could not isolate hotkey component creation cleanup.'
}
$componentFailureCleanup = $loadBody.Substring($componentAdd, $unloadStart - $componentAdd)
$partialDeactivate = $componentFailureCleanup.IndexOf('PatchActivation.Deactivate();')
$partialCacheClear = $componentFailureCleanup.IndexOf('RecentFieldTiles.Clear();')
$partialComponentCleanup = $componentFailureCleanup.IndexOf('DestroyHotkeyComponent();')
$partialPatchCleanup = $componentFailureCleanup.IndexOf('CleanupResolvedPatches(')
$partialLeaseRelease = $componentFailureCleanup.IndexOf('InstanceLease.Release(this);')
if ($partialDeactivate -lt 0 -or
    $partialCacheClear -le $partialDeactivate -or
    $partialComponentCleanup -le $partialCacheClear -or
    $partialPatchCleanup -le $partialComponentCleanup -or
    $partialLeaseRelease -le $partialPatchCleanup) {
    throw 'Partial AddComponent failure must deactivate callbacks, clear recent tiles, clean the component and patches, then release the lease.'
}

if ($plugin -match 'Player\.SkipWorkThrottle\s*=') {
    throw 'AutoModRange must not mutate SkipWorkThrottle.'
}

if ($plugin -match 'catch\s*\([^)]*\)?\s*\{\s*compat\s*=\s*true\s*;') {
    throw 'Vehicle compatibility exceptions must fail closed.'
}

if ($plugin -match '_harmony\.UnpatchSelf\(\)' -or $plugin -match 'PatchBatch') {
    throw 'Patch cleanup must unpatch and verify each resolved target by plugin GUID.'
}

if ($plugin -match 'RecentFieldTiles\.Remember') {
    throw 'Recent-field history must be published through the delayed batch only.'
}

$activationStart = $plugin.IndexOf('private bool TryActivateRuntimePatches()')
$activationEnd = $plugin.IndexOf('private static MethodInfo? ResolveMethodByTypeName', $activationStart)
if ($activationStart -lt 0 -or $activationEnd -le $activationStart) {
    throw 'Could not isolate the runtime patch activation method.'
}
$activationBody = $plugin.Substring($activationStart, $activationEnd - $activationStart)
$resolutionCalls = [regex]::Matches($activationBody, '(?m)^\s*ResolvePatch\(')
if ($resolutionCalls.Count -ne 7) {
    throw "Expected seven pre-resolved runtime patches, found $($resolutionCalls.Count)."
}
$lastResolution = $activationBody.LastIndexOf('ResolvePatch(')
$firstHarmonyCleanup = $activationBody.IndexOf('PatchOwnerCleanup.Cleanup')
$activationWrite = $activationBody.IndexOf('PatchActivation.TryActivate')
if ($firstHarmonyCleanup -le $lastResolution -or $activationWrite -le $lastResolution) {
    throw 'Every target and patch MethodInfo must be resolved before any Harmony cleanup or apply path.'
}

$candidateStart = $plugin.IndexOf('FarmTile nt = farm.GetTile(nid);')
$candidateEnd = $plugin.IndexOf('if (DebugLog.Value && SwathSuccessLogGate.ShouldPass', $candidateStart)
if ($candidateStart -lt 0 -or $candidateEnd -le $candidateStart) {
    throw 'Could not isolate the candidate-tile path.'
}
$candidateBody = $plugin.Substring($candidateStart, $candidateEnd - $candidateStart)
$stateGate = $candidateBody.IndexOf('if (!IsWorkableState(nt.TileState)) continue;')
$actionGate = $candidateBody.IndexOf('!IsActionCandidate(')
$compatGate = $candidateBody.IndexOf('centerTile.IsVehicleCompatible(')
$addTile = $candidateBody.IndexOf('tileList.Add(nt);')
$stageTile = $candidateBody.IndexOf('pendingRecentFields.Stage(nkey);')
if ($stateGate -lt 0 -or $actionGate -lt 0 -or $compatGate -lt 0 -or $addTile -lt 0 -or $stageTile -lt 0 -or
    $stateGate -ge $addTile -or $actionGate -ge $addTile -or $compatGate -ge $addTile -or $stageTile -le $addTile) {
    throw 'Candidate recent-field writes must be staged only after state/action/compatibility gates and a successful Add.'
}

if ($plugin -notmatch 'if \(IsCacheableRecentFieldTile\(bt\)\)\s*pendingRecentFields\.Stage' -or
    $plugin.IndexOf('pendingRecentFields.CommitTo') -le $plugin.IndexOf('tileList.Add(nt);')) {
    throw 'Base cache entries must be cacheable and the delayed batch must commit after swath growth.'
}

function Get-SourceSection {
    param(
        [Parameter(Mandatory)] [string] $Text,
        [Parameter(Mandatory)] [string] $StartMarker,
        [Parameter(Mandatory)] [string] $EndMarker
    )

    $start = $Text.IndexOf($StartMarker)
    $end = $Text.IndexOf($EndMarker, $start + $StartMarker.Length)
    if ($start -lt 0 -or $end -le $start) {
        throw "Could not isolate source section '$StartMarker'."
    }

    return $Text.Substring($start, $end - $start)
}

$updateCallback = Get-SourceSection $plugin 'internal static class UpdateFarmTiles_Patch' 'internal static class ReDoAutoTractor_Patch'
$redoCallback = Get-SourceSection $plugin 'internal static class ReDoAutoTractor_Patch' 'internal static class StartWorking_Patch'
$startWorkingCallbacks = Get-SourceSection $plugin 'internal static class StartWorking_Patch' 'internal static class SelectedTilesTractorWork_Patch'
$selectedCallbacks = Get-SourceSection $plugin 'internal static class SelectedTilesTractorWork_Patch' 'internal static class ClearCurrentFarm_Patch'
$clearCallback = Get-SourceSection $plugin 'internal static class ClearCurrentFarm_Patch' '// Hotkeys:'
$selectedWidenStart = $selectedCallbacks.IndexOf('private static void Widen(LocalPlayer player, string source)', [System.StringComparison]::Ordinal)
$selectedWiden = if ($selectedWidenStart -ge 0) { $selectedCallbacks.Substring($selectedWidenStart) } else { '' }
$selectedTry = $selectedWiden.IndexOf('try', [System.StringComparison]::Ordinal)
$contextualTilesRead = $selectedWiden.IndexOf('player.ContextualTiles', [System.StringComparison]::Ordinal)
$selectedCatch = $selectedWiden.IndexOf('catch (Exception error)', [System.StringComparison]::Ordinal)
if ($selectedWidenStart -lt 0 -or
    $selectedTry -lt 0 -or
    $contextualTilesRead -le $selectedTry -or
    $selectedCatch -le $contextualTilesRead) {
    throw 'SelectedTilesTractorWork must read ContextualTiles inside its callback exception boundary.'
}
$callbackGuards = @(
    @{ Name = 'UpdateFarmTiles postfix'; Text = $updateCallback; Marker = 'internal static void Postfix(' },
    @{ Name = 'ReDoAutoTractor prefix'; Text = $redoCallback; Marker = 'internal static void Prefix(' },
    @{ Name = 'StartWorking list prefix'; Text = $startWorkingCallbacks; Marker = 'internal static void PrefixList(' },
    @{ Name = 'StartWorking rotation prefix'; Text = $startWorkingCallbacks; Marker = 'internal static void PrefixListWithRotation(' },
    @{ Name = 'SelectedTilesTractorWork Apply prefix'; Text = $selectedCallbacks; Marker = 'internal static void ApplyPrefix(' },
    @{ Name = 'SelectedTilesTractorWork Check prefix'; Text = $selectedCallbacks; Marker = 'internal static void CheckPrefix(' },
    @{ Name = 'ClearCurrentFarm postfix'; Text = $clearCallback; Marker = 'internal static void Postfix()' }
)
foreach ($callback in $callbackGuards) {
    $method = $callback.Text.IndexOf($callback.Marker)
    $body = if ($method -ge 0) { $callback.Text.IndexOf('{', $method + $callback.Marker.Length) } else { -1 }
    $firstStatement = if ($body -ge 0) { $callback.Text.Substring($body + 1).TrimStart() } else { '' }
    if (-not $firstStatement.StartsWith('if (!Plugin.RuntimeActive) return;', [System.StringComparison]::Ordinal)) {
        throw "Harmony callback '$($callback.Name)' must begin with the runtime-active gate."
    }
}

if ($plugin -notmatch 'if \(!RuntimeActive\) return;') {
    throw 'The shared widening and retargeting paths must also fail closed through the runtime-active gate.'
}

if ($changelog -match '\batomic(?:ally)?\b' -or $plugin -match 'byte-identical') {
    throw 'Reader-facing text must not overpromise atomic or byte-identical behavior.'
}

$compatibilityTestContracts = @(
    'MatchingFingerprintsAreAccepted',
    'MismatchedFingerprintFailsClosed',
    'MissingFileFailsClosed',
    'ReadFailureFailsClosed'
)
foreach ($contract in $compatibilityTestContracts) {
    if ($compatibilityTests -notmatch $contract) {
        throw "Missing runtime fingerprint test: $contract"
    }
}
if ([regex]::Matches($compatibilityTests, 'RuntimeCompatibility\.Evaluate\(').Count -lt 4) {
    throw 'Fingerprint match, mismatch, missing, and read-failure decisions must exercise the pure evaluator.'
}

if ($benchmark -notmatch 'baseline HashSet without preallocation' -or
    $benchmark -notmatch 'current pre-sized HashSet' -or
    $benchmark -match 'current HashSet baseline|pre-sized HashSet candidate') {
    throw 'Benchmark labels must call the old unallocated strategy baseline and the pre-sized implementation current.'
}

$gameAssemblyHash = '59e12cfc960591d0636584f77d2d3befa14f26a394628a16f8b117f186fa2df5'
$metadataHash = '74c9138f2a21928f0ebb20eb61fc3ea9bb7b7e5a70867af0e58cbd970294788c'
foreach ($document in @($readme, $installReadme)) {
    if ($document -notmatch $gameAssemblyHash -or $document -notmatch $metadataHash) {
        throw 'README and installation instructions must publish both supported binary fingerprints.'
    }
}
if ($readme -notmatch 'does not disable the plugin' -or
    $installReadme -notmatch '不会停用整个插件' -or
    $changelog -notmatch 'warning-only diagnostic') {
    throw 'Reader-facing compatibility text must explain the warning-only fingerprint diagnostic.'
}

$requiredSafety = @(
    'class SingleInstanceLease',
    'class ManagedComponentCleanup',
    'class CompatibilityFailurePolicy',
    'class AppendOnlyTransaction',
    'class RuntimePatchActivation',
    'class PatchOwnerCleanup',
    'class RecentTileWriteBatch',
    'class FarmScopedRecentTileCache',
    'class IntervalGate',
    'class SwathCapacity'
)
foreach ($pattern in $requiredSafety) {
    if ($safety -notmatch $pattern) {
        throw "Missing managed safety seam: $pattern"
    }
}

$componentCleanupTestContracts = @(
    'ManagedNullIsAlreadyClean',
    'UnityStyleDestroyedWrapperIsAlreadyClean',
    'LiveComponentIsDeactivatedBeforeDestroy',
    'CleanupFailureIsReturnedForARetry'
)
foreach ($contract in $componentCleanupTestContracts) {
    if ($componentCleanupTests -notmatch $contract) {
        throw "Missing managed component cleanup test: $contract"
    }
}

$testProjects = @($manifest.testProjects)
if ($testProjects.Count -ne 1 -or
    $testProjects[0] -cne 'tests/FarmTogether2.AutoModRangeMod.Tests/FarmTogether2.AutoModRangeMod.Tests.csproj') {
    throw 'AutoModRange manifest must declare its managed regression test project.'
}

if ($manifest.supportedSteamBuild -cne '26706497') {
    throw 'AutoModRange supported Steam build changed unexpectedly.'
}

Write-Output '[automodrange-regression-guards] OK'
