using Xunit;

namespace FarmTogether2.AutoModRangeMod.Tests;

public sealed class SingleInstanceLeaseTests
{
    [Fact]
    public void DuplicateAndRepeatedAcquireAreRejectedUntilOwnerReleases()
    {
        var lease = new SingleInstanceLease<object>();
        object first = new();
        object second = new();

        Assert.True(lease.TryAcquire(first));
        Assert.False(lease.TryAcquire(first));
        Assert.False(lease.TryAcquire(second));
        Assert.True(lease.IsOwnedBy(first));
        Assert.Same(first, lease.GetOwner());

        Assert.False(lease.Release(second));
        Assert.True(lease.IsOwnedBy(first));
        Assert.True(lease.Release(first));
        Assert.Null(lease.GetOwner());
        Assert.True(lease.TryAcquire(second));
        Assert.True(lease.IsOwnedBy(second));
    }

    [Fact]
    public void RejectedDuplicateCannotPublishProcessWideState()
    {
        var lease = new SingleInstanceLease<object>();
        object first = new();
        object duplicate = new();
        string? publishedState = null;

        bool TryPublish(object owner, string value)
        {
            if (!lease.TryAcquire(owner)) return false;

            Assert.True(lease.IsOwnedBy(owner));
            publishedState = value;
            return true;
        }

        Assert.True(TryPublish(first, "first-owner"));
        Assert.False(TryPublish(duplicate, "duplicate-owner"));
        Assert.Equal("first-owner", publishedState);
        Assert.True(lease.IsOwnedBy(first));
    }
}
