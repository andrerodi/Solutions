namespace AndRod.Solutions.Infrastructure.SystemUsage;

/// <summary>
/// CPU time of the whole machine since boot, summed over all logical processors, in seconds per mode.
/// </summary>
/// <param name="User">User code, including low-priority (nice) processes.</param>
/// <param name="System">Kernel code, including interrupt handling.</param>
/// <param name="Idle">Nothing to run.</param>
/// <param name="IoWait">Idle while waiting for I/O; Linux only.</param>
/// <param name="Steal">Taken by the hypervisor for other virtual machines; Linux only.</param>
public sealed record MachineCpuTimes(double User, double System, double Idle, double IoWait, double Steal)
{
    /// <summary>Time the processors were working (for this machine or, with steal, for another).</summary>
    public double Busy => User + System + Steal;

    public double Total => Busy + Idle + IoWait;
}

/// <summary>Physical memory of the whole machine.</summary>
/// <param name="AvailableBytes">
/// What can be given to processes without swapping, including caches the OS would drop; not just the unused memory.
/// </param>
public sealed record MachineMemory(long TotalBytes, long AvailableBytes)
{
    public long UsedBytes => TotalBytes - AvailableBytes;
}

/// <summary>Reads the CPU time and memory of the whole machine, not just of this process.</summary>
public interface IMachineStats
{
    /// <returns><c>null</c> if this operating system is not supported or the values could not be read.</returns>
    MachineCpuTimes? ReadCpuTimes();

    /// <returns><c>null</c> if this operating system is not supported or the values could not be read.</returns>
    MachineMemory? ReadMemory();
}

internal static class MachineStats
{
    public static IMachineStats ForCurrentOs()
    {
        if (OperatingSystem.IsLinux())
        {
            return new LinuxMachineStats();
        }

        if (OperatingSystem.IsWindows())
        {
            return new WindowsMachineStats();
        }

        return new UnsupportedMachineStats();
    }

    private sealed class UnsupportedMachineStats : IMachineStats
    {
        public MachineCpuTimes? ReadCpuTimes() => null;

        public MachineMemory? ReadMemory() => null;
    }
}
