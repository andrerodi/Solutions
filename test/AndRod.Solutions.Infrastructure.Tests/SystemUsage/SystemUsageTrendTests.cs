using AndRod.Solutions.Infrastructure.SystemUsage;

namespace AndRod.Solutions.Infrastructure.Tests.SystemUsage;

public sealed class SystemUsageTrendTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 24, 8, 0, 0, TimeSpan.Zero);

    /// <summary>One sample every 10 s; the process uses <paramref name="cpuPerInterval"/> CPU seconds per interval.</summary>
    private static List<SystemUsageSample> Samples(params double[] cpuPerInterval)
    {
        List<SystemUsageSample> samples = [Sample(0, cpuSeconds: 0, workingSet: 0, delay: null)];
        double cpu = 0;

        for (int i = 0; i < cpuPerInterval.Length; i++)
        {
            cpu += cpuPerInterval[i];
            samples.Add(Sample(i + 1, cpu, workingSet: (i + 1) * 100, delay: (i + 1) / 1000.0));
        }

        return samples;
    }

    private static SystemUsageSample Sample(int index, double cpuSeconds, long workingSet, double? delay) =>
        new()
        {
            Timestamp = Start.AddSeconds(index * 10),
            CpuCount = 1,
            ProcessCpuSeconds = cpuSeconds,
            WorkingSetBytes = workingSet,
            MaxDispatchDelaySeconds = delay,
        };

    [Fact]
    public void Of_WithFewSamples_HasAPointPerInterval()
    {
        List<SystemUsagePoint> trend = [.. SystemUsageTrend.Of(Samples(1, 2, 5), maxPoints: 10)];

        Assert.Equal(
            [Start.AddSeconds(10), Start.AddSeconds(20), Start.AddSeconds(30)],
            trend.Select(p => p.Timestamp)
        );
        Assert.Equal([0.1, 0.2, 0.5], trend.Select(p => p.Rates.ProcessCpu));
        Assert.Equal([100L, 200L, 300L], trend.Select(p => p.Sample.WorkingSetBytes));
        Assert.Equal([0.001, 0.002, 0.003], trend.Select(p => p.MaxDispatchDelaySeconds));
    }

    [Fact]
    public void Of_WithMoreIntervalsThanPoints_AveragesRatesAndKeepsTheLongestDelayPerPoint()
    {
        // 6 intervals into 3 points: 2 intervals each, ending with the latest sample.
        List<SystemUsagePoint> trend = [.. SystemUsageTrend.Of(Samples(1, 3, 2, 2, 0, 6), maxPoints: 3)];

        Assert.Equal(
            [Start.AddSeconds(20), Start.AddSeconds(40), Start.AddSeconds(60)],
            trend.Select(p => p.Timestamp)
        );
        Assert.Equal([0.2, 0.2, 0.3], trend.Select(p => p.Rates.ProcessCpu));
        Assert.Equal([200L, 400L, 600L], trend.Select(p => p.Sample.WorkingSetBytes));
        Assert.Equal([0.002, 0.004, 0.006], trend.Select(p => p.MaxDispatchDelaySeconds));
    }

    [Fact]
    public void Of_WithFewerThanTwoSamples_IsEmpty()
    {
        Assert.Empty(SystemUsageTrend.Of(Samples(), maxPoints: 10));
    }
}
