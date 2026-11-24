using System.Globalization;
using System.Runtime.InteropServices;

namespace AndRod.Solutions.Infrastructure.SystemUsage;

/// <summary>
/// Reads the machine's CPU time from <c>/proc/stat</c> and its memory from <c>/proc/meminfo</c>; on other systems
/// every read returns <c>null</c>.
/// </summary>
internal sealed class LinuxMachineStats : IMachineStats
{
    private const int SC_CLK_TCK = 2;

    /// <summary>The unit of <c>/proc/stat</c>; practically always 100.</summary>
    private readonly double _ticksPerSecond = ReadTicksPerSecond();

    public MachineCpuTimes? ReadCpuTimes() =>
        ReadFile("/proc/stat") is { } stat ? ParseCpuTimes(stat, _ticksPerSecond) : null;

    public MachineMemory? ReadMemory() => ReadFile("/proc/meminfo") is { } meminfo ? ParseMemory(meminfo) : null;

    /// <summary>Parses the first line of <c>/proc/stat</c>, the sum over all processors.</summary>
    internal static MachineCpuTimes? ParseCpuTimes(string stat, double ticksPerSecond)
    {
        foreach (string line in stat.Split('\n'))
        {
            if (!line.StartsWith("cpu ", StringComparison.Ordinal))
            {
                continue;
            }

            // cpu user nice system idle iowait irq softirq steal guest guest_nice; older kernels have fewer columns.
            // Guest time is already included in user and nice.
            long[] ticks = [.. line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(ParseLong)];

            double Seconds(params int[] columns) =>
                columns.Where(c => c < ticks.Length).Sum(c => ticks[c]) / ticksPerSecond;

            return new MachineCpuTimes(
                User: Seconds(0, 1),
                System: Seconds(2, 5, 6),
                Idle: Seconds(3),
                IoWait: Seconds(4),
                Steal: Seconds(7)
            );
        }

        return null;
    }

    /// <summary>Parses <c>MemTotal</c> and <c>MemAvailable</c> (Linux 3.14 and later) of <c>/proc/meminfo</c>.</summary>
    internal static MachineMemory? ParseMemory(string meminfo)
    {
        long? total = null;
        long? available = null;

        foreach (string line in meminfo.Split('\n'))
        {
            if (line.StartsWith("MemTotal:", StringComparison.Ordinal))
            {
                total = ParseKilobytes(line);
            }
            else if (line.StartsWith("MemAvailable:", StringComparison.Ordinal))
            {
                available = ParseKilobytes(line);
            }
        }

        return total is { } t && available is { } a ? new MachineMemory(t, a) : null;
    }

    /// <summary>E.g. <c>MemTotal:       16123056 kB</c>.</summary>
    private static long ParseKilobytes(string line) =>
        ParseLong(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1]) * 1024;

    private static long ParseLong(string value) => long.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture);

    private static string? ReadFile(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static double ReadTicksPerSecond()
    {
        try
        {
            long ticks = Sysconf(SC_CLK_TCK);
            return ticks > 0 ? ticks : 100;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return 100;
        }
    }

    /// <summary>Returns a C <c>long</c>: 32 bits on 32-bit Linux, hence <see cref="nint"/>.</summary>
    [DllImport("libc", EntryPoint = "sysconf")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern nint Sysconf(int name);
}
