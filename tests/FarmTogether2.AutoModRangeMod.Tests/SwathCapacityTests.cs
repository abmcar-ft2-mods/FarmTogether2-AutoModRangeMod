using System;
using Xunit;

namespace FarmTogether2.AutoModRangeMod;

public sealed class SwathCapacityTests
{
    [Theory]
    [InlineData(6, 4, 4, 87)]
    [InlineData(1, 0, 0, 2)]
    [InlineData(12, 2, 3, 47)]
    public void CapacityIncludesVanillaFootprintAndBoundedCandidateRectangle(
        int baseTileCount,
        int xRadius,
        int yRadius,
        int expected)
    {
        Assert.Equal(expected, SwathCapacity.Calculate(baseTileCount, xRadius, yRadius));
    }

    [Fact]
    public void InvalidOrOverflowingDimensionsFailExplicitly()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SwathCapacity.Calculate(-1, 1, 1));
        Assert.Throws<OverflowException>(() => SwathCapacity.Calculate(int.MaxValue, 1, 1));
    }
}
