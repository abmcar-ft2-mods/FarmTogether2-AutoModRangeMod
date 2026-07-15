using System;
using System.Collections.Generic;
using Xunit;

namespace FarmTogether2.AutoModRangeMod;

public sealed class RuntimePatchActivationTests
{
    [Fact]
    public void RuntimeBecomesActiveOnlyAfterEveryOwnerIsVerified()
    {
        var activation = new RuntimePatchActivation<string>();
        var owners = new HashSet<string>();
        string[] targets = { "core", "optional" };

        PatchActivationResult<string> result = activation.TryActivate(
            new Action[]
            {
                () => owners.Add("core"),
                () => owners.Add("optional"),
            },
            targets,
            removeOwner: target => owners.Remove(target),
            hasOwner: target => owners.Contains(target));

        Assert.True(result.IsActive);
        Assert.True(activation.IsActive);
        Assert.Equal(PatchActivationStage.Active, result.Stage);
        Assert.Equal(targets, owners);
    }

    [Fact]
    public void ResidualCoreOrOptionalOwnerKeepsRuntimeInactive()
    {
        var activation = new RuntimePatchActivation<string>();
        var owners = new HashSet<string> { "core", "optional" };
        string[] targets = { "core", "optional" };

        PatchActivationResult<string> result = activation.TryActivate(
            new Action[]
            {
                () => throw new InvalidOperationException("must not apply while stale owners remain"),
                () => throw new InvalidOperationException("must not apply while stale owners remain"),
            },
            targets,
            removeOwner: _ => { },
            hasOwner: target => owners.Contains(target));

        Assert.False(result.IsActive);
        Assert.False(activation.IsActive);
        Assert.Equal(PatchActivationStage.PreCleanup, result.Stage);
        Assert.Equal(targets, result.Cleanup.ResidualTargets);
    }

    [Fact]
    public void CleanupExceptionKeepsRuntimeInactiveEvenWhenOwnerInspectionLooksClean()
    {
        var activation = new RuntimePatchActivation<string>();

        PatchActivationResult<string> result = activation.TryActivate(
            new Action[] { () => throw new InvalidOperationException("must not run") },
            new[] { "core" },
            removeOwner: _ => throw new NotSupportedException("unpatch failed"),
            hasOwner: _ => false);

        Assert.False(result.IsActive);
        Assert.False(activation.IsActive);
        Assert.Equal(PatchActivationStage.PreCleanup, result.Stage);
        Assert.Single(result.Cleanup.Failures);
        Assert.Empty(result.Cleanup.ResidualTargets);
    }

    [Fact]
    public void ApplyFailureCleansOwnersAndLeavesRuntimeInactive()
    {
        var activation = new RuntimePatchActivation<string>();
        var owners = new HashSet<string>();
        var applyFailure = new InvalidOperationException("second patch failed");

        PatchActivationResult<string> result = activation.TryActivate(
            new Action[]
            {
                () => owners.Add("core"),
                () => throw applyFailure,
            },
            new[] { "core", "optional" },
            removeOwner: target => owners.Remove(target),
            hasOwner: target => owners.Contains(target));

        Assert.False(result.IsActive);
        Assert.False(activation.IsActive);
        Assert.Equal(PatchActivationStage.Apply, result.Stage);
        Assert.Same(applyFailure, result.Failure);
        Assert.True(result.Cleanup.IsClean);
        Assert.Empty(owners);
    }

    [Fact]
    public void MissingOwnerAfterApplyTriggersCleanupAndKeepsRuntimeInactive()
    {
        var activation = new RuntimePatchActivation<string>();
        var owners = new HashSet<string>();

        PatchActivationResult<string> result = activation.TryActivate(
            new Action[]
            {
                () => owners.Add("core"),
                () => { },
            },
            new[] { "core", "lifecycle" },
            removeOwner: target => owners.Remove(target),
            hasOwner: target => owners.Contains(target));

        Assert.False(result.IsActive);
        Assert.False(activation.IsActive);
        Assert.Equal(PatchActivationStage.OwnershipVerification, result.Stage);
        Assert.Equal(new[] { "lifecycle" }, result.MissingOwners);
        Assert.True(result.Cleanup.IsClean);
        Assert.Empty(owners);
    }

    [Fact]
    public void CleanupAttemptsEveryTargetAfterAnUnpatchFailure()
    {
        var attempted = new List<string>();
        var owners = new HashSet<string> { "core", "optional", "lifecycle" };

        PatchCleanupResult<string> cleanup = PatchOwnerCleanup.Cleanup(
            new[] { "core", "optional", "lifecycle" },
            removeOwner: target =>
            {
                attempted.Add(target);
                if (target == "core")
                    throw new InvalidOperationException("core unpatch failed");
                owners.Remove(target);
            },
            hasOwner: target => owners.Contains(target));

        Assert.Equal(new[] { "core", "optional", "lifecycle" }, attempted);
        Assert.Equal(new[] { "core" }, cleanup.ResidualTargets);
        Assert.Single(cleanup.Failures);
        Assert.False(cleanup.IsClean);
    }

    [Fact]
    public void OwnerInspectionFailureIsReportedAsAnUnverifiedResidual()
    {
        PatchCleanupResult<string> cleanup = PatchOwnerCleanup.Cleanup(
            new[] { "core" },
            removeOwner: _ => { },
            hasOwner: _ => throw new InvalidOperationException("inspection failed"));

        Assert.Equal(new[] { "core" }, cleanup.ResidualTargets);
        Assert.Single(cleanup.Failures);
        Assert.False(cleanup.IsClean);
    }

    [Fact]
    public void InvalidReactivationRequestDeactivatesThePreviousRuntime()
    {
        var activation = new RuntimePatchActivation<string>();
        var owners = new HashSet<string>();
        activation.TryActivate(
            new Action[] { () => owners.Add("core") },
            new[] { "core" },
            removeOwner: target => owners.Remove(target),
            hasOwner: target => owners.Contains(target));
        Assert.True(activation.IsActive);

        Assert.Throws<ArgumentException>(() => activation.TryActivate(
            Array.Empty<Action>(),
            new[] { "core" },
            removeOwner: target => owners.Remove(target),
            hasOwner: target => owners.Contains(target)));

        Assert.False(activation.IsActive);
    }
}
