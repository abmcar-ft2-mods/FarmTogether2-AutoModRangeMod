using System;
using System.Collections.Generic;
using Xunit;

namespace FarmTogether2.AutoModRangeMod.Tests;

public sealed class ManagedComponentCleanupTests
{
    [Fact]
    public void ManagedNullIsAlreadyClean()
    {
        Exception? failure = ManagedComponentCleanup.DeactivateAndDestroy<FakeComponent>(
            component: null,
            isAlreadyDestroyed: _ => throw new InvalidOperationException("null has no Unity state"),
            deactivate: _ => throw new InvalidOperationException("null cannot be deactivated"),
            destroy: _ => throw new InvalidOperationException("null cannot be destroyed"));

        Assert.Null(failure);
    }

    [Fact]
    public void UnityStyleDestroyedWrapperIsAlreadyClean()
    {
        var component = new FakeComponent { IsDestroyed = true };

        Exception? failure = ManagedComponentCleanup.DeactivateAndDestroy(
            component,
            value => value.IsDestroyed,
            value => value.Events.Add("deactivated"),
            value => value.Events.Add("destroyed"));

        Assert.Null(failure);
        Assert.Empty(component.Events);
    }

    [Fact]
    public void LiveComponentIsDeactivatedBeforeDestroy()
    {
        var component = new FakeComponent();

        Exception? failure = ManagedComponentCleanup.DeactivateAndDestroy(
            component,
            value => value.IsDestroyed,
            value => value.Events.Add("deactivated"),
            value => value.Events.Add("destroyed"));

        Assert.Null(failure);
        Assert.Equal(new[] { "deactivated", "destroyed" }, component.Events);
    }

    [Fact]
    public void CleanupFailureIsReturnedForARetry()
    {
        var component = new FakeComponent();
        var expected = new InvalidOperationException("native wrapper failed");

        Exception? failure = ManagedComponentCleanup.DeactivateAndDestroy(
            component,
            value => value.IsDestroyed,
            _ => throw expected,
            value => value.Events.Add("destroyed"));

        Assert.Same(expected, failure);
        Assert.Empty(component.Events);
    }

    private sealed class FakeComponent
    {
        internal bool IsDestroyed { get; set; }
        internal List<string> Events { get; } = new List<string>();
    }
}
