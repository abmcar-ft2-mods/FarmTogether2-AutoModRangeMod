using System;
using System.Collections.Generic;

namespace FarmTogether2.AutoModRangeMod
{
    internal sealed class SingleInstanceLease<TOwner>
        where TOwner : class
    {
        private readonly object _lock = new object();
        private TOwner? _owner;

        internal bool TryAcquire(TOwner owner)
        {
            if (owner == null) throw new ArgumentNullException(nameof(owner));
            lock (_lock)
            {
                if (_owner != null) return false;
                _owner = owner;
                return true;
            }
        }

        internal bool IsOwnedBy(TOwner owner)
        {
            if (owner == null) throw new ArgumentNullException(nameof(owner));
            lock (_lock) return ReferenceEquals(_owner, owner);
        }

        internal TOwner? GetOwner()
        {
            lock (_lock) return _owner;
        }

        internal bool Release(TOwner owner)
        {
            if (owner == null) throw new ArgumentNullException(nameof(owner));
            lock (_lock)
            {
                if (!ReferenceEquals(_owner, owner)) return false;
                _owner = null;
                return true;
            }
        }
    }

    internal static class ManagedComponentCleanup
    {
        internal static Exception? DeactivateAndDestroy<TComponent>(
            TComponent? component,
            Func<TComponent, bool> isAlreadyDestroyed,
            Action<TComponent> deactivate,
            Action<TComponent> destroy)
            where TComponent : class
        {
            if (isAlreadyDestroyed == null) throw new ArgumentNullException(nameof(isAlreadyDestroyed));
            if (deactivate == null) throw new ArgumentNullException(nameof(deactivate));
            if (destroy == null) throw new ArgumentNullException(nameof(destroy));
            if (ReferenceEquals(component, null)) return null;

            try
            {
                if (isAlreadyDestroyed(component)) return null;

                deactivate(component);
                destroy(component);
                return null;
            }
            catch (Exception failure)
            {
                return failure;
            }
        }
    }

    internal sealed class IntervalGate
    {
        private bool _hasPassed;
        private double _lastPassedAt;

        internal bool ShouldPass(double now, double intervalSeconds)
        {
            if (double.IsNaN(now) || double.IsInfinity(now))
                throw new ArgumentOutOfRangeException(nameof(now));
            if (double.IsNaN(intervalSeconds) || double.IsInfinity(intervalSeconds) || intervalSeconds < 0d)
                throw new ArgumentOutOfRangeException(nameof(intervalSeconds));

            if (_hasPassed && now >= _lastPassedAt && now - _lastPassedAt < intervalSeconds)
                return false;

            _hasPassed = true;
            _lastPassedAt = now;
            return true;
        }
    }

    internal sealed class CompatibilityFailurePolicy
    {
        private readonly IntervalGate _warningGate = new IntervalGate();

        internal bool RejectAfterException(double now, double warningIntervalSeconds, out bool shouldWarn)
        {
            shouldWarn = _warningGate.ShouldPass(now, warningIntervalSeconds);
            return false;
        }
    }

    internal static class SwathCapacity
    {
        internal static int Calculate(int baseTileCount, int xRadius, int yRadius)
        {
            if (baseTileCount < 0) throw new ArgumentOutOfRangeException(nameof(baseTileCount));
            if (xRadius < 0) throw new ArgumentOutOfRangeException(nameof(xRadius));
            if (yRadius < 0) throw new ArgumentOutOfRangeException(nameof(yRadius));

            return checked(baseTileCount + checked((xRadius * 2 + 1) * (yRadius * 2 + 1)));
        }
    }

    internal static class AppendOnlyTransaction
    {
        internal static Exception RollbackOrCombine(
            Exception failure,
            int originalCount,
            Func<int> getCount,
            Action<int> removeAt)
        {
            if (failure == null) throw new ArgumentNullException(nameof(failure));
            if (originalCount < 0) throw new ArgumentOutOfRangeException(nameof(originalCount));
            if (getCount == null) throw new ArgumentNullException(nameof(getCount));
            if (removeAt == null) throw new ArgumentNullException(nameof(removeAt));

            try
            {
                int currentCount = getCount();
                while (currentCount > originalCount)
                {
                    removeAt(currentCount - 1);
                    int nextCount = getCount();
                    if (nextCount >= currentCount)
                        throw new InvalidOperationException("Append rollback did not reduce the collection count.");
                    currentCount = nextCount;
                }

                if (currentCount != originalCount)
                    throw new InvalidOperationException(
                        $"Append rollback cannot restore {originalCount} items because the collection now has {currentCount}.");

                return failure;
            }
            catch (Exception rollbackFailure)
            {
                return new AggregateException("Swath update failed and its appended tiles could not be fully rolled back.",
                    failure, rollbackFailure);
            }
        }
    }

    internal readonly struct PatchCleanupFailure<TTarget>
    {
        internal PatchCleanupFailure(TTarget target, Exception failure)
        {
            Target = target;
            Failure = failure ?? throw new ArgumentNullException(nameof(failure));
        }

        internal TTarget Target { get; }
        internal Exception Failure { get; }
    }

    internal sealed class PatchCleanupResult<TTarget>
    {
        internal PatchCleanupResult(
            IReadOnlyList<TTarget> residualTargets,
            IReadOnlyList<PatchCleanupFailure<TTarget>> failures)
        {
            ResidualTargets = residualTargets ?? throw new ArgumentNullException(nameof(residualTargets));
            Failures = failures ?? throw new ArgumentNullException(nameof(failures));
        }

        internal IReadOnlyList<TTarget> ResidualTargets { get; }
        internal IReadOnlyList<PatchCleanupFailure<TTarget>> Failures { get; }
        internal bool IsClean => ResidualTargets.Count == 0 && Failures.Count == 0;

        internal static PatchCleanupResult<TTarget> Empty { get; } =
            new PatchCleanupResult<TTarget>(Array.Empty<TTarget>(), Array.Empty<PatchCleanupFailure<TTarget>>());
    }

    internal static class PatchOwnerCleanup
    {
        internal static PatchCleanupResult<TTarget> Cleanup<TTarget>(
            IReadOnlyList<TTarget> targets,
            Action<TTarget> removeOwner,
            Func<TTarget, bool> hasOwner)
        {
            if (targets == null) throw new ArgumentNullException(nameof(targets));
            if (removeOwner == null) throw new ArgumentNullException(nameof(removeOwner));
            if (hasOwner == null) throw new ArgumentNullException(nameof(hasOwner));

            var residualTargets = new List<TTarget>();
            var failures = new List<PatchCleanupFailure<TTarget>>();

            for (int i = 0; i < targets.Count; i++)
            {
                TTarget target = targets[i];
                try
                {
                    removeOwner(target);
                }
                catch (Exception failure)
                {
                    failures.Add(new PatchCleanupFailure<TTarget>(target, failure));
                }

                try
                {
                    if (hasOwner(target))
                        AddUnique(residualTargets, target);
                }
                catch (Exception failure)
                {
                    failures.Add(new PatchCleanupFailure<TTarget>(target, failure));
                    AddUnique(residualTargets, target);
                }
            }

            return new PatchCleanupResult<TTarget>(residualTargets, failures);
        }

        private static void AddUnique<TTarget>(List<TTarget> targets, TTarget target)
        {
            if (!targets.Contains(target))
                targets.Add(target);
        }
    }

    internal enum PatchActivationStage
    {
        Active,
        PreCleanup,
        Apply,
        OwnershipVerification,
    }

    internal sealed class PatchActivationResult<TTarget>
    {
        internal PatchActivationResult(
            PatchActivationStage stage,
            Exception? failure,
            PatchCleanupResult<TTarget> cleanup,
            IReadOnlyList<TTarget> missingOwners,
            IReadOnlyList<PatchCleanupFailure<TTarget>> ownershipInspectionFailures)
        {
            Stage = stage;
            Failure = failure;
            Cleanup = cleanup ?? throw new ArgumentNullException(nameof(cleanup));
            MissingOwners = missingOwners ?? throw new ArgumentNullException(nameof(missingOwners));
            OwnershipInspectionFailures = ownershipInspectionFailures
                ?? throw new ArgumentNullException(nameof(ownershipInspectionFailures));
        }

        internal PatchActivationStage Stage { get; }
        internal Exception? Failure { get; }
        internal PatchCleanupResult<TTarget> Cleanup { get; }
        internal IReadOnlyList<TTarget> MissingOwners { get; }
        internal IReadOnlyList<PatchCleanupFailure<TTarget>> OwnershipInspectionFailures { get; }
        internal bool IsActive => Stage == PatchActivationStage.Active;
    }

    internal sealed class RuntimePatchActivation<TTarget>
    {
        private volatile bool _active;

        internal bool IsActive => _active;

        internal void Deactivate()
        {
            _active = false;
        }

        internal PatchActivationResult<TTarget> TryActivate(
            IReadOnlyList<Action> applySteps,
            IReadOnlyList<TTarget> targets,
            Action<TTarget> removeOwner,
            Func<TTarget, bool> hasOwner)
        {
            Deactivate();
            if (applySteps == null) throw new ArgumentNullException(nameof(applySteps));
            if (targets == null) throw new ArgumentNullException(nameof(targets));
            if (removeOwner == null) throw new ArgumentNullException(nameof(removeOwner));
            if (hasOwner == null) throw new ArgumentNullException(nameof(hasOwner));
            if (applySteps.Count != targets.Count)
                throw new ArgumentException("Each patch target must have exactly one apply step.", nameof(applySteps));

            PatchCleanupResult<TTarget> preCleanup = PatchOwnerCleanup.Cleanup(targets, removeOwner, hasOwner);
            if (!preCleanup.IsClean)
            {
                return FailureResult(PatchActivationStage.PreCleanup, null, preCleanup);
            }

            try
            {
                for (int i = 0; i < applySteps.Count; i++)
                {
                    Action step = applySteps[i]
                        ?? throw new InvalidOperationException($"Patch step {i} is null.");
                    step();
                }
            }
            catch (Exception patchFailure)
            {
                PatchCleanupResult<TTarget> cleanup = PatchOwnerCleanup.Cleanup(targets, removeOwner, hasOwner);
                return FailureResult(PatchActivationStage.Apply, patchFailure, cleanup);
            }

            var missingOwners = new List<TTarget>();
            var inspectionFailures = new List<PatchCleanupFailure<TTarget>>();
            for (int i = 0; i < targets.Count; i++)
            {
                TTarget target = targets[i];
                try
                {
                    if (!hasOwner(target))
                        missingOwners.Add(target);
                }
                catch (Exception failure)
                {
                    inspectionFailures.Add(new PatchCleanupFailure<TTarget>(target, failure));
                }
            }

            if (missingOwners.Count > 0 || inspectionFailures.Count > 0)
            {
                PatchCleanupResult<TTarget> cleanup = PatchOwnerCleanup.Cleanup(targets, removeOwner, hasOwner);
                return new PatchActivationResult<TTarget>(
                    PatchActivationStage.OwnershipVerification,
                    null,
                    cleanup,
                    missingOwners,
                    inspectionFailures);
            }

            _active = true;
            return new PatchActivationResult<TTarget>(
                PatchActivationStage.Active,
                null,
                PatchCleanupResult<TTarget>.Empty,
                Array.Empty<TTarget>(),
                Array.Empty<PatchCleanupFailure<TTarget>>());
        }

        private static PatchActivationResult<TTarget> FailureResult(
            PatchActivationStage stage,
            Exception? failure,
            PatchCleanupResult<TTarget> cleanup)
        {
            return new PatchActivationResult<TTarget>(
                stage,
                failure,
                cleanup,
                Array.Empty<TTarget>(),
                Array.Empty<PatchCleanupFailure<TTarget>>());
        }
    }

    internal sealed class RecentTileWriteBatch
    {
        private readonly List<int> _tileKeys;

        internal RecentTileWriteBatch(int initialCapacity)
        {
            if (initialCapacity < 0) throw new ArgumentOutOfRangeException(nameof(initialCapacity));
            _tileKeys = new List<int>(initialCapacity);
        }

        internal int Count => _tileKeys.Count;

        internal void Stage(int tileKey)
        {
            _tileKeys.Add(tileKey);
        }

        internal void CommitTo(FarmScopedRecentTileCache cache, long farmIdentity, double now)
        {
            if (cache == null) throw new ArgumentNullException(nameof(cache));
            cache.RememberBatch(farmIdentity, _tileKeys, now);
        }
    }

    internal sealed class FarmScopedRecentTileCache
    {
        private readonly double _ttlSeconds;
        private readonly double _pruneIntervalSeconds;
        private readonly Dictionary<int, double> _seenAt = new Dictionary<int, double>();
        private bool _hasFarm;
        private long _farmIdentity;
        private bool _hasPruned;
        private double _lastPrunedAt;

        internal FarmScopedRecentTileCache(double ttlSeconds, double pruneIntervalSeconds)
        {
            if (double.IsNaN(ttlSeconds) || double.IsInfinity(ttlSeconds) || ttlSeconds < 0d)
                throw new ArgumentOutOfRangeException(nameof(ttlSeconds));
            if (double.IsNaN(pruneIntervalSeconds) || double.IsInfinity(pruneIntervalSeconds) || pruneIntervalSeconds < 0d)
                throw new ArgumentOutOfRangeException(nameof(pruneIntervalSeconds));

            _ttlSeconds = ttlSeconds;
            _pruneIntervalSeconds = pruneIntervalSeconds;
        }

        internal int Count => _seenAt.Count;

        internal void Remember(long farmIdentity, int tileKey, double now)
        {
            ValidateNow(now);
            SwitchFarmIfNeeded(farmIdentity);
            PruneIfDue(now);
            _seenAt[tileKey] = now;
        }

        internal void RememberBatch(long farmIdentity, IReadOnlyList<int> tileKeys, double now)
        {
            if (tileKeys == null) throw new ArgumentNullException(nameof(tileKeys));
            ValidateNow(now);
            SwitchFarmIfNeeded(farmIdentity);
            PruneIfDue(now);
            for (int i = 0; i < tileKeys.Count; i++)
                _seenAt[tileKeys[i]] = now;
        }

        internal bool IsRecent(long farmIdentity, int tileKey, double now)
        {
            ValidateNow(now);
            SwitchFarmIfNeeded(farmIdentity);
            if (!_seenAt.TryGetValue(tileKey, out double seenAt)) return false;

            if (now - seenAt <= _ttlSeconds) return true;

            _seenAt.Remove(tileKey);
            return false;
        }

        internal void Clear()
        {
            _seenAt.Clear();
            _hasFarm = false;
            _farmIdentity = 0L;
            _hasPruned = false;
            _lastPrunedAt = 0d;
        }

        private void SwitchFarmIfNeeded(long farmIdentity)
        {
            if (_hasFarm && _farmIdentity == farmIdentity) return;

            _seenAt.Clear();
            _farmIdentity = farmIdentity;
            _hasFarm = true;
            _hasPruned = false;
            _lastPrunedAt = 0d;
        }

        private void PruneIfDue(double now)
        {
            if (_hasPruned && now >= _lastPrunedAt && now - _lastPrunedAt < _pruneIntervalSeconds)
                return;

            _hasPruned = true;
            _lastPrunedAt = now;
            if (_seenAt.Count == 0) return;

            var expired = new List<int>();
            foreach (KeyValuePair<int, double> pair in _seenAt)
            {
                if (now - pair.Value > _ttlSeconds)
                    expired.Add(pair.Key);
            }

            for (int i = 0; i < expired.Count; i++)
                _seenAt.Remove(expired[i]);
        }

        private static void ValidateNow(double now)
        {
            if (double.IsNaN(now) || double.IsInfinity(now))
                throw new ArgumentOutOfRangeException(nameof(now));
        }
    }
}
