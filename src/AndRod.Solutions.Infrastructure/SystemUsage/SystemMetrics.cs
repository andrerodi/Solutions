using System.Diagnostics;
using System.Diagnostics.Metrics;
using AndRod.Solutions.Base.Telemetry;
using Microsoft.Extensions.Options;

namespace AndRod.Solutions.Infrastructure.SystemUsage;

/// <summary>
/// The resource usage of the machine and of this process that the built-in <c>System.Runtime</c> meter does not
/// cover, under the meter <see cref="METER_NAME"/>. Registered as a singleton.
/// </summary>
/// <remarks>
/// Uses the OpenTelemetry semantic convention names where one exists (<c>system.*</c>, <c>process.uptime</c>), so
/// dashboards built for them work. Everything is observed when collected, except the thread pool's dispatch delay,
/// which <see cref="ThreadPoolProbe"/> records.
/// </remarks>
public sealed class SystemMetrics
{
    public const string METER_NAME = "AndRod.Solutions.System";

    public const string TAG_CPU_MODE = "cpu.mode";
    public const string TAG_MEMORY_STATE = "system.memory.state";
    public const string TAG_FILESYSTEM_STATE = "system.filesystem.state";
    public const string TAG_FILESYSTEM_MOUNTPOINT = "system.filesystem.mountpoint";

    private readonly IMachineStats _machine;
    private readonly string? _databasePath;
    private readonly string _volumePath;
    private readonly DateTime _processStartedAt;
    private readonly Histogram<double> _dispatchDelay;

    public SystemMetrics(IMeterFactory meterFactory, IMachineStats machine, IOptions<SystemUsageOptions> options)
    {
        ArgumentNullException.ThrowIfNull(meterFactory);
        ArgumentNullException.ThrowIfNull(machine);
        ArgumentNullException.ThrowIfNull(options);

        _machine = machine;
        _databasePath = options.Value.DatabasePath is { Length: > 0 } path ? Path.GetFullPath(path) : null;
        _volumePath = Path.GetDirectoryName(_databasePath) ?? AppContext.BaseDirectory;

        using (Process process = Process.GetCurrentProcess())
        {
            _processStartedAt = process.StartTime.ToUniversalTime();
        }

        Meter meter = Meter = meterFactory.Create(METER_NAME);

        meter.CreateObservableCounter(
            "system.cpu.time",
            ObserveCpuTime,
            "s",
            "CPU time of the whole machine by mode, summed over all logical processors."
        );
        meter.CreateObservableUpDownCounter(
            "system.memory.usage",
            ObserveMemoryUsage,
            "By",
            "Physical memory of the whole machine in use and available; available includes caches the OS would drop."
        );
        meter.CreateObservableUpDownCounter(
            "system.memory.limit",
            ObserveMemoryLimit,
            "By",
            "Physical memory of the whole machine."
        );
        meter.CreateObservableUpDownCounter(
            "system.filesystem.usage",
            ObserveFilesystemUsage,
            "By",
            "Used and free space of the volume that holds the database."
        );
        meter.CreateObservableUpDownCounter(
            "system.filesystem.limit",
            ObserveFilesystemLimit,
            "By",
            "Size of the volume that holds the database."
        );
        meter.CreateObservableUpDownCounter(
            "androd.database.size",
            ObserveDatabaseSize,
            "By",
            "Size of the SQLite database, including its write-ahead log."
        );
        meter.CreateObservableGauge(
            "process.uptime",
            () => (DateTime.UtcNow - _processStartedAt).TotalSeconds,
            "s",
            "Time since this process started."
        );
        meter.CreateObservableUpDownCounter(
            "androd.process.handles",
            ObserveHandles,
            "{handle}",
            "Handles (Windows) or file descriptors (Linux) this process holds open; a steady rise is a leak."
        );
        _dispatchDelay = meter.CreateHistogram(
            "androd.thread_pool.dispatch_delay",
            "s",
            "How long a work item waited in the thread pool's queue before it ran; long waits delay every poll and publish.",
            tags: null,
            MetricConventions.DurationAdvice
        );
    }

    /// <summary>This instance's meter; other instances (e.g. of other service providers) share its name.</summary>
    internal Meter Meter { get; }

    public void RecordDispatchDelay(TimeSpan delay) => _dispatchDelay.Record(delay.TotalSeconds);

    private IEnumerable<Measurement<double>> ObserveCpuTime()
    {
        if (_machine.ReadCpuTimes() is not { } times)
        {
            return [];
        }

        return
        [
            new(times.User, new KeyValuePair<string, object?>(TAG_CPU_MODE, "user")),
            new(times.System, new KeyValuePair<string, object?>(TAG_CPU_MODE, "system")),
            new(times.Idle, new KeyValuePair<string, object?>(TAG_CPU_MODE, "idle")),
            new(times.IoWait, new KeyValuePair<string, object?>(TAG_CPU_MODE, "iowait")),
            new(times.Steal, new KeyValuePair<string, object?>(TAG_CPU_MODE, "steal")),
        ];
    }

    private IEnumerable<Measurement<long>> ObserveMemoryUsage()
    {
        if (_machine.ReadMemory() is not { } memory)
        {
            return [];
        }

        return
        [
            new(memory.UsedBytes, new KeyValuePair<string, object?>(TAG_MEMORY_STATE, "used")),
            new(memory.AvailableBytes, new KeyValuePair<string, object?>(TAG_MEMORY_STATE, "free")),
        ];
    }

    private IEnumerable<Measurement<long>> ObserveMemoryLimit() =>
        _machine.ReadMemory() is { } memory ? [new(memory.TotalBytes)] : [];

    private IEnumerable<Measurement<long>> ObserveFilesystemUsage()
    {
        if (ReadVolume() is not { } volume)
        {
            return [];
        }

        KeyValuePair<string, object?> mountpoint = new(TAG_FILESYSTEM_MOUNTPOINT, volume.Mountpoint);

        return
        [
            new(volume.Total - volume.Free, new(TAG_FILESYSTEM_STATE, "used"), mountpoint),
            new(volume.Free, new(TAG_FILESYSTEM_STATE, "free"), mountpoint),
        ];
    }

    private IEnumerable<Measurement<long>> ObserveFilesystemLimit() =>
        ReadVolume() is { } volume
            ? [new(volume.Total, new KeyValuePair<string, object?>(TAG_FILESYSTEM_MOUNTPOINT, volume.Mountpoint))]
            : [];

    private IEnumerable<Measurement<long>> ObserveDatabaseSize()
    {
        if (_databasePath is null)
        {
            return [];
        }

        // SQLite keeps recent writes in the -wal file until a checkpoint copies them into the database.
        long size = new[] { _databasePath, _databasePath + "-wal", _databasePath + "-shm" }
            .Select(path => new FileInfo(path))
            .Where(file => file.Exists)
            .Sum(file => file.Length);

        return [new(size)];
    }

    private static long ObserveHandles()
    {
        using Process process = Process.GetCurrentProcess();
        return process.HandleCount;
    }

    /// <summary>Free is what this process may use, which can be less than the volume's free space (quotas).</summary>
    private (string Mountpoint, long Total, long Free)? ReadVolume()
    {
        try
        {
            DriveInfo drive = new(_volumePath);
            return (drive.RootDirectory.FullName, drive.TotalSize, drive.AvailableFreeSpace);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
