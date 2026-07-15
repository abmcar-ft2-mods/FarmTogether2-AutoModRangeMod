using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Xunit;
using Xunit.Abstractions;

namespace FarmTogether2.AutoModRangeMod;

public sealed class SwathHashSetBenchmarkTests
{
    private readonly ITestOutputHelper _output;

    public SwathHashSetBenchmarkTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    [Trait("Category", "Benchmark")]
    public void CurrentPreSizedHashSetStrategyReportsAllocationAndThroughput()
    {
        const int iterations = 10_000;
        const int samples = 5;
        int presizedCapacity = SwathCapacity.Calculate(baseTileCount: 6, xRadius: 4, yRadius: 4);
        _ = RunStrategy(1_000, initialCapacity: 0);
        _ = RunStrategy(1_000, presizedCapacity);

        Measurement baseline = Measure(iterations, samples, initialCapacity: 0);
        Measurement current = Measure(iterations, samples, presizedCapacity);

        _output.WriteLine(
            $"baseline HashSet without preallocation: iterations={iterations}, samples={samples}, " +
            $"median={baseline.NanosecondsPerOperation:F1} ns/op, allocated={baseline.AllocatedBytesPerOperation:F1} B/op");
        _output.WriteLine(
            $"current pre-sized HashSet: capacity={presizedCapacity}, median={current.NanosecondsPerOperation:F1} ns/op, " +
            $"allocated={current.AllocatedBytesPerOperation:F1} B/op");

        Assert.True(baseline.NanosecondsPerOperation > 0);
        Assert.True(baseline.AllocatedBytesPerOperation > 0);
        Assert.True(current.NanosecondsPerOperation > 0);
        Assert.True(current.AllocatedBytesPerOperation > 0);
    }

    private static Measurement Measure(int iterations, int samples, int initialCapacity)
    {
        var elapsedNanosecondsPerOperation = new double[samples];
        var allocatedBytesPerOperation = new double[samples];
        int expectedChecksum = RunStrategy(1, initialCapacity);

        for (int sample = 0; sample < samples; sample++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
            long timestampBefore = Stopwatch.GetTimestamp();
            int checksum = RunStrategy(iterations, initialCapacity);
            long timestampAfter = Stopwatch.GetTimestamp();
            long allocatedAfter = GC.GetAllocatedBytesForCurrentThread();

            Assert.Equal(expectedChecksum * iterations, checksum);
            elapsedNanosecondsPerOperation[sample] =
                (timestampAfter - timestampBefore) * 1_000_000_000d / Stopwatch.Frequency / iterations;
            allocatedBytesPerOperation[sample] = (allocatedAfter - allocatedBefore) / (double)iterations;
        }

        Array.Sort(elapsedNanosecondsPerOperation);
        Array.Sort(allocatedBytesPerOperation);
        Assert.True(elapsedNanosecondsPerOperation.All(value => value > 0));
        Assert.True(allocatedBytesPerOperation.All(value => value > 0));
        return new Measurement(
            elapsedNanosecondsPerOperation[samples / 2],
            allocatedBytesPerOperation[samples / 2]);
    }

    private static int RunStrategy(int iterations, int initialCapacity)
    {
        int checksum = 0;
        for (int iteration = 0; iteration < iterations; iteration++)
        {
            var seen = initialCapacity == 0
                ? new HashSet<int>()
                : new HashSet<int>(initialCapacity);
            for (int baseTile = 0; baseTile < 6; baseTile++)
                seen.Add(baseTile);

            for (int x = -4; x <= 4; x++)
            {
                for (int y = -4; y <= 4; y++)
                    seen.Add(((x + 100) << 16) | (y + 100));
            }

            checksum += seen.Count;
        }

        return checksum;
    }

    private readonly record struct Measurement(double NanosecondsPerOperation, double AllocatedBytesPerOperation);
}
