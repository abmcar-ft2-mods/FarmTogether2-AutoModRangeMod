using Xunit;

namespace FarmTogether2.AutoModRangeMod;

public sealed class CompatibilityFailurePolicyTests
{
    [Fact]
    public void ExceptionIsFailClosedAndWarningIsRateLimited()
    {
        var policy = new CompatibilityFailurePolicy();

        Assert.False(policy.RejectAfterException(10, 5, out bool firstWarning));
        Assert.True(firstWarning);

        Assert.False(policy.RejectAfterException(14.999, 5, out bool suppressedWarning));
        Assert.False(suppressedWarning);

        Assert.False(policy.RejectAfterException(15, 5, out bool nextWarning));
        Assert.True(nextWarning);
    }

    [Fact]
    public void WorkStateFailureCannotSuppressTileCompatibilityWarning()
    {
        var workStateFailures = new CompatibilityFailurePolicy();
        var tileCompatibilityFailures = new CompatibilityFailurePolicy();

        Assert.False(workStateFailures.RejectAfterException(10, 5, out bool workStateWarning));
        Assert.True(workStateWarning);

        Assert.False(tileCompatibilityFailures.RejectAfterException(10.1, 5, out bool tileWarning));
        Assert.True(tileWarning);
    }
}
