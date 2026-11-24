using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace AndRod.Solutions.Infrastructure.SystemUsage;

/// <summary>Reads the machine's CPU time with <c>GetSystemTimes</c> and its memory with <c>GlobalMemoryStatusEx</c>.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsMachineStats : IMachineStats
{
    /// <summary><c>FILETIME</c> counts 100-nanosecond intervals.</summary>
    private const double FILETIME_TICKS_PER_SECOND = 10_000_000;

    public MachineCpuTimes? ReadCpuTimes()
    {
        if (!GetSystemTimes(out long idle, out long kernel, out long user))
        {
            return null;
        }

        // Kernel time includes the idle time.
        return new MachineCpuTimes(
            User: user / FILETIME_TICKS_PER_SECOND,
            System: (kernel - idle) / FILETIME_TICKS_PER_SECOND,
            Idle: idle / FILETIME_TICKS_PER_SECOND,
            IoWait: 0,
            Steal: 0
        );
    }

    public MachineMemory? ReadMemory()
    {
        MemoryStatusEx status = new() { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };

        return GlobalMemoryStatusEx(ref status)
            ? new MachineMemory((long)status.TotalPhys, (long)status.AvailPhys)
            : null;
    }

    [DllImport("kernel32", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out long idleTime, out long kernelTime, out long userTime);

    [DllImport("kernel32", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }
}
