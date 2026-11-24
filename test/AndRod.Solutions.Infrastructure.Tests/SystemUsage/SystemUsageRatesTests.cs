using AndRod.Solutions.Infrastructure.SystemUsage;

namespace AndRod.Solutions.Infrastructure.Tests.SystemUsage;

public sealed class SystemUsageRatesTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 24, 8, 0, 0, TimeSpan.Zero);

    private static readonly SystemUsageSample Previous = new()
    {
        Timestamp = Start,
        CpuCount = 4,
        ProcessCpuSeconds = 100,
        MachineCpuBusySeconds = 1000,
        MachineCpuTotalSeconds = 4000,
        GcPauseSeconds = 2,
        Gen2Collections = 7,
        ExceptionCount = 50,
    };

    [Fact]
    public void Since_DividesTheIncreasesByTheElapsedTime()
    {
        SystemUsageSample current = Previous with
        {
            Timestamp = Start.AddSeconds(10),
            // 10 s on 4 processors: 40 s of CPU time available.
            ProcessCpuSeconds = 110,
            MachineCpuBusySeconds = 1030,
            MachineCpuTotalSeconds = 4040,
            GcPauseSeconds = 2.5,
            Gen2Collections = 9,
            ExceptionCount = 70,
        };

        SystemUsageRates rates = SystemUsageRates.Since(Previous, current);

        Assert.Equal(current.Timestamp, rates.Timestamp);
        Assert.Equal(0.25, rates.ProcessCpu);
        Assert.Equal(0.75, rates.MachineCpu);
        Assert.Equal(0.05, rates.GcPause);
        Assert.Equal(2, rates.Gen2Collections);
        Assert.Equal(2, rates.ExceptionsPerSecond);
    }

    [Fact]
    public void Since_WithoutAValueInBothSamples_LeavesItsRateEmpty()
    {
        SystemUsageSample current = Previous with
        {
            Timestamp = Start.AddSeconds(10),
            MachineCpuBusySeconds = null,
            MachineCpuTotalSeconds = null,
        };

        Assert.Null(SystemUsageRates.Since(Previous, current).MachineCpu);
    }
}
