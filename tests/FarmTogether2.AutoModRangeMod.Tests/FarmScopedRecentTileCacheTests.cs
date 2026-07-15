using Xunit;

namespace FarmTogether2.AutoModRangeMod;

public sealed class FarmScopedRecentTileCacheTests
{
    [Fact]
    public void SwitchingFarmClearsSameCoordinateHistory()
    {
        var cache = new FarmScopedRecentTileCache(ttlSeconds: 45, pruneIntervalSeconds: 5);
        const int key = 0x00100020;

        cache.Remember(farmIdentity: 101, key, now: 10);
        Assert.True(cache.IsRecent(farmIdentity: 101, key, now: 20));

        Assert.False(cache.IsRecent(farmIdentity: 202, key, now: 20));
        Assert.Equal(0, cache.Count);

        cache.Remember(farmIdentity: 202, key, now: 21);
        Assert.False(cache.IsRecent(farmIdentity: 101, key, now: 22));
    }

    [Fact]
    public void ExpiredEntryIsRemovedAtTheTtlBoundary()
    {
        var cache = new FarmScopedRecentTileCache(ttlSeconds: 45, pruneIntervalSeconds: 5);

        cache.Remember(farmIdentity: 101, tileKey: 7, now: 10);

        Assert.True(cache.IsRecent(farmIdentity: 101, tileKey: 7, now: 55));
        Assert.False(cache.IsRecent(farmIdentity: 101, tileKey: 7, now: 55.001));
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void PeriodicPruneRemovesOtherExpiredEntries()
    {
        var cache = new FarmScopedRecentTileCache(ttlSeconds: 45, pruneIntervalSeconds: 5);

        cache.Remember(farmIdentity: 101, tileKey: 1, now: 0);
        cache.Remember(farmIdentity: 101, tileKey: 2, now: 46);

        Assert.Equal(1, cache.Count);
        Assert.True(cache.IsRecent(farmIdentity: 101, tileKey: 2, now: 46));
    }

    [Fact]
    public void ClearPreventsSameNativePointerFromReusingHistory()
    {
        var cache = new FarmScopedRecentTileCache(ttlSeconds: 45, pruneIntervalSeconds: 5);

        cache.Remember(farmIdentity: 101, tileKey: 7, now: 10);
        cache.Clear();

        Assert.False(cache.IsRecent(farmIdentity: 101, tileKey: 7, now: 11));
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void StagedWritesRemainInvisibleUntilBatchCommit()
    {
        var cache = new FarmScopedRecentTileCache(ttlSeconds: 45, pruneIntervalSeconds: 5);
        var batch = new RecentTileWriteBatch(initialCapacity: 2);

        batch.Stage(tileKey: 7);
        batch.Stage(tileKey: 8);
        Assert.False(cache.IsRecent(farmIdentity: 101, tileKey: 7, now: 10));
        Assert.False(cache.IsRecent(farmIdentity: 101, tileKey: 8, now: 10));

        batch.CommitTo(cache, farmIdentity: 101, now: 11);

        Assert.True(cache.IsRecent(farmIdentity: 101, tileKey: 7, now: 11));
        Assert.True(cache.IsRecent(farmIdentity: 101, tileKey: 8, now: 11));
    }

    [Fact]
    public void DiscardingAFailedSwathBatchDoesNotPublishHistory()
    {
        var cache = new FarmScopedRecentTileCache(ttlSeconds: 45, pruneIntervalSeconds: 5);
        var failedSwathBatch = new RecentTileWriteBatch(initialCapacity: 1);

        failedSwathBatch.Stage(tileKey: 7);

        Assert.False(cache.IsRecent(farmIdentity: 101, tileKey: 7, now: 10));
        Assert.Equal(0, cache.Count);
    }
}
