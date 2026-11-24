namespace AndRod.Solutions.Infrastructure.SystemUsage;

/// <summary>
/// The values of the system instruments at one moment. Totals (seconds, collections, exceptions) only grow; compare
/// two samples with <see cref="SystemUsageRates.Since"/> to get how fast. <c>null</c> where the instrument reported
/// nothing, e.g. the machine's CPU on an unsupported OS.
/// </summary>
public sealed record SystemUsageSample
{
    public required DateTimeOffset Timestamp { get; init; }

    /// <summary>CPU time this process used since it started, all processors and modes together.</summary>
    public double? ProcessCpuSeconds { get; init; }

    /// <summary>Logical processors this process may use.</summary>
    public long? CpuCount { get; init; }

    /// <summary>CPU time the whole machine was busy since boot.</summary>
    public double? MachineCpuBusySeconds { get; init; }

    /// <summary>CPU time of the whole machine since boot, busy or not.</summary>
    public double? MachineCpuTotalSeconds { get; init; }

    /// <summary>Physical memory this process uses.</summary>
    public long? WorkingSetBytes { get; init; }

    /// <summary>Managed objects on the GC heap after the latest collection, all generations together.</summary>
    public long? GcHeapBytes { get; init; }

    public long? MachineMemoryUsedBytes { get; init; }

    public long? MachineMemoryTotalBytes { get; init; }

    /// <summary>Time all threads were paused by the GC since this process started.</summary>
    public double? GcPauseSeconds { get; init; }

    /// <summary>Full (gen2) collections since this process started; the expensive ones.</summary>
    public long? Gen2Collections { get; init; }

    public long? ThreadPoolThreads { get; init; }

    public long? ThreadPoolQueueLength { get; init; }

    /// <summary>The longest a probe work item waited in the thread pool since the previous sample.</summary>
    public double? MaxDispatchDelaySeconds { get; init; }

    /// <summary>Exceptions thrown since the sampler started, caught or not.</summary>
    public long ExceptionCount { get; init; }

    public long? Handles { get; init; }

    public double? UptimeSeconds { get; init; }

    public long? DiskFreeBytes { get; init; }

    public long? DiskTotalBytes { get; init; }

    public long? DatabaseBytes { get; init; }
}

/// <summary>How fast the totals of <see cref="SystemUsageSample"/> grew between two samples.</summary>
/// <param name="ProcessCpu">Share of all processors this process used, 0 to 1.</param>
/// <param name="MachineCpu">Share of all processors the whole machine used, 0 to 1.</param>
/// <param name="GcPause">Share of the time this process was paused by the GC, 0 to 1.</param>
/// <param name="Gen2Collections">Full collections between the two samples.</param>
public sealed record SystemUsageRates(
    DateTimeOffset Timestamp,
    double? ProcessCpu,
    double? MachineCpu,
    double? GcPause,
    long? Gen2Collections,
    double ExceptionsPerSecond
)
{
    public static SystemUsageRates Since(SystemUsageSample previous, SystemUsageSample current)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(current);

        double seconds = (current.Timestamp - previous.Timestamp).TotalSeconds;

        double? PerSecond(double? before, double? after) =>
            seconds > 0 && before is { } b && after is { } a ? (a - b) / seconds : null;

        double? machineTotal = current.MachineCpuTotalSeconds - previous.MachineCpuTotalSeconds;

        return new SystemUsageRates(
            current.Timestamp,
            ProcessCpu: PerSecond(previous.ProcessCpuSeconds, current.ProcessCpuSeconds) / current.CpuCount,
            MachineCpu: machineTotal > 0
                ? (current.MachineCpuBusySeconds - previous.MachineCpuBusySeconds) / machineTotal
                : null,
            GcPause: PerSecond(previous.GcPauseSeconds, current.GcPauseSeconds),
            Gen2Collections: current.Gen2Collections - previous.Gen2Collections,
            ExceptionsPerSecond: PerSecond(previous.ExceptionCount, current.ExceptionCount) ?? 0
        );
    }
}
