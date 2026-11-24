using AndRod.Solutions.Infrastructure.SystemUsage;

namespace AndRod.Solutions.Infrastructure.Tests.SystemUsage;

/// <summary>Parsing <c>/proc/stat</c> and <c>/proc/meminfo</c>, with text as the Linux kernel writes it.</summary>
public sealed class LinuxMachineStatsTests
{
    [Fact]
    public void ParseCpuTimes_GroupsTheKernelColumnsIntoModes_InSeconds()
    {
        // user nice system idle iowait irq softirq steal guest guest_nice
        const string stat = """
            cpu  1000 200 300 4000 500 60 40 70 0 0
            cpu0 500 100 150 2000 250 30 20 35 0 0
            intr 12345
            """;

        MachineCpuTimes? times = LinuxMachineStats.ParseCpuTimes(stat, ticksPerSecond: 100);

        Assert.Equal(new MachineCpuTimes(User: 12, System: 4, Idle: 40, IoWait: 5, Steal: 0.7), times);
    }

    [Fact]
    public void ParseCpuTimes_WithoutAnAggregateCpuLine_ReturnsNull()
    {
        Assert.Null(LinuxMachineStats.ParseCpuTimes("intr 12345", ticksPerSecond: 100));
    }

    [Fact]
    public void ParseMemory_ReadsTotalAndAvailable_InBytes()
    {
        const string meminfo = """
            MemTotal:       16123056 kB
            MemFree:         1000000 kB
            MemAvailable:    6278676 kB
            Buffers:          123456 kB
            """;

        MachineMemory? memory = LinuxMachineStats.ParseMemory(meminfo);

        Assert.Equal(new MachineMemory(TotalBytes: 16123056L * 1024, AvailableBytes: 6278676L * 1024), memory);
    }

    [Fact]
    public void ParseMemory_WithoutMemAvailable_ReturnsNull()
    {
        Assert.Null(LinuxMachineStats.ParseMemory("MemTotal:       16123056 kB"));
    }

    [Fact]
    public void MachineCpuTimes_BusyExcludesIdleAndIoWait()
    {
        MachineCpuTimes times = new(User: 12, System: 4, Idle: 40, IoWait: 5, Steal: 0.7);

        Assert.Equal(16.7, times.Busy, precision: 10);
        Assert.Equal(61.7, times.Total, precision: 10);
    }

    [Fact]
    public void Read_OnThisMachine_ReturnsPlausibleValues()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Reads /proc, which only Linux has.");

        LinuxMachineStats stats = new();

        Assert.True(stats.ReadCpuTimes()?.Total > 0);
        MachineMemory? memory = stats.ReadMemory();
        Assert.NotNull(memory);
        Assert.InRange(memory.AvailableBytes, 1, memory.TotalBytes);
    }
}
