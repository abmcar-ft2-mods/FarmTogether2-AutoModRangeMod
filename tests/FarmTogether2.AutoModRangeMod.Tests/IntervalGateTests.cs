using Xunit;

namespace FarmTogether2.AutoModRangeMod;

public sealed class IntervalGateTests
{
    [Fact]
    public void SuccessTrafficCannotSuppressIndependentErrorGate()
    {
        var successGate = new IntervalGate();
        var errorGate = new IntervalGate();

        Assert.True(successGate.ShouldPass(1, 0.5));
        Assert.True(successGate.ShouldPass(1.5, 0.5));
        Assert.True(successGate.ShouldPass(2, 0.5));

        Assert.True(errorGate.ShouldPass(2, 5));
        Assert.False(errorGate.ShouldPass(6.999, 5));
        Assert.True(errorGate.ShouldPass(7, 5));
    }

    [Fact]
    public void ClockRewindStartsANewInterval()
    {
        var gate = new IntervalGate();

        Assert.True(gate.ShouldPass(100, 5));
        Assert.True(gate.ShouldPass(2, 5));
    }
}
