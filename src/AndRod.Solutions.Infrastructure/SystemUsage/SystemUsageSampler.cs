using System.Diagnostics.Metrics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace AndRod.Solutions.Infrastructure.SystemUsage;

/// <summary>
/// Reads the <c>System.Runtime</c> and <see cref="SystemMetrics"/> instruments every
/// <see cref="SystemUsageOptions.SampleInterval"/> and keeps the last <see cref="SystemUsageOptions.History"/> in
/// memory, for the health page. Registered as a singleton.
/// </summary>
/// <remarks>
/// Listens to the same instruments the OpenTelemetry exporter does, so the page and the exported metrics never
/// disagree; nothing is measured twice. The history is lost on restart.
/// </remarks>
public sealed class SystemUsageSampler : BackgroundService
{
    private const string RUNTIME_METER = "System.Runtime";
    private const string EXCEPTIONS = "dotnet.exceptions";
    private const string DISPATCH_DELAY = "androd.thread_pool.dispatch_delay";

    /// <summary>The tags whose values get a total of their own, e.g. <c>system.cpu.time:idle</c>.</summary>
    private static readonly string[] SplitTags =
    [
        SystemMetrics.TAG_CPU_MODE,
        SystemMetrics.TAG_MEMORY_STATE,
        SystemMetrics.TAG_FILESYSTEM_STATE,
        "gc.heap.generation",
    ];

    private readonly SystemUsageOptions _options;
    private readonly TimeProvider _time;
    private readonly MeterListener _listener = new();
    private readonly int _capacity;
    private readonly Queue<SystemUsageSample> _samples = [];
    private readonly Lock _samplesLock = new();

    /// <summary>Observed values of the current <see cref="TakeSample"/>; only touched under <see cref="_sampleLock"/>.</summary>
    private readonly Dictionary<string, double> _observed = [];
    private readonly Lock _sampleLock = new();

    /// <summary>Recorded from any thread at any time, unlike observed values.</summary>
    private readonly Lock _recordedLock = new();
    private long _exceptionCount;
    private double? _maxDispatchDelay;

    public SystemUsageSampler(SystemMetrics metrics, IOptions<SystemUsageOptions> options, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(metrics);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);

        _options = options.Value;
        _time = time;
        _capacity = Math.Max(1, (int)(_options.History / _options.SampleInterval));

        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == RUNTIME_METER || instrument.Meter == metrics.Meter)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<int>((i, value, tags, _) => OnMeasurement(i, value, tags));
        _listener.SetMeasurementEventCallback<long>((i, value, tags, _) => OnMeasurement(i, value, tags));
        _listener.SetMeasurementEventCallback<double>((i, value, tags, _) => OnMeasurement(i, value, tags));
        // Also creates the System.Runtime instruments, which the runtime only does once something listens.
        _listener.Start();
    }

    /// <summary>Raised on the sampler's thread after each new sample.</summary>
    public event Action? Sampled;

    /// <summary>Oldest first.</summary>
    public IReadOnlyList<SystemUsageSample> Samples
    {
        get
        {
            lock (_samplesLock)
            {
                return [.. _samples];
            }
        }
    }

    public SystemUsageSample? Latest
    {
        get
        {
            lock (_samplesLock)
            {
                return _samples.Count > 0 ? _samples.Last() : null;
            }
        }
    }

    public override void Dispose()
    {
        _listener.Dispose();
        base.Dispose();
    }

    /// <summary>Reads every instrument now and adds the result to <see cref="Samples"/>.</summary>
    public SystemUsageSample TakeSample()
    {
        SystemUsageSample sample;

        lock (_sampleLock)
        {
            _observed.Clear();
            _listener.RecordObservableInstruments();
            sample = CreateSample();
        }

        lock (_samplesLock)
        {
            if (_samples.Count == _capacity)
            {
                _samples.Dequeue();
            }

            _samples.Enqueue(sample);
        }

        Sampled?.Invoke();
        return sample;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(_options.SampleInterval, _time);

        try
        {
            do
            {
                TakeSample();
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host is stopping.
        }
    }

    private void OnMeasurement(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        if (!instrument.IsObservable)
        {
            OnRecorded(instrument.Name, value);
            return;
        }

        // Observable instruments only report during RecordObservableInstruments, under _sampleLock.
        Add(instrument.Name, value);

        foreach (KeyValuePair<string, object?> tag in tags)
        {
            if (Array.IndexOf(SplitTags, tag.Key) >= 0)
            {
                Add($"{instrument.Name}:{tag.Value}", value);
            }
        }
    }

    private void Add(string key, double value) => _observed[key] = _observed.GetValueOrDefault(key) + value;

    private void OnRecorded(string name, double value)
    {
        lock (_recordedLock)
        {
            switch (name)
            {
                case EXCEPTIONS:
                    _exceptionCount += (long)value;
                    break;
                case DISPATCH_DELAY:
                    _maxDispatchDelay = Math.Max(_maxDispatchDelay ?? 0, value);
                    break;
            }
        }
    }

    private SystemUsageSample CreateSample()
    {
        long exceptionCount;
        double? maxDispatchDelay;

        lock (_recordedLock)
        {
            exceptionCount = _exceptionCount;
            maxDispatchDelay = _maxDispatchDelay;
            _maxDispatchDelay = null;
        }

        double? cpuIdle = Value("system.cpu.time:idle");
        double? cpuIoWait = Value("system.cpu.time:iowait");
        double? cpuTotal = Value("system.cpu.time");

        return new SystemUsageSample
        {
            Timestamp = _time.GetUtcNow(),
            ProcessCpuSeconds = Value("dotnet.process.cpu.time"),
            CpuCount = Long("dotnet.process.cpu.count"),
            MachineCpuBusySeconds = cpuTotal - cpuIdle - (cpuIoWait ?? 0),
            MachineCpuTotalSeconds = cpuTotal,
            WorkingSetBytes = Long("dotnet.process.memory.working_set"),
            GcHeapBytes = Long("dotnet.gc.last_collection.heap.size"),
            MachineMemoryUsedBytes = Long("system.memory.usage:used"),
            MachineMemoryTotalBytes = Long("system.memory.limit"),
            GcPauseSeconds = Value("dotnet.gc.pause.time"),
            // Reported only once a gen2 collection happened.
            Gen2Collections = Long("dotnet.gc.collections:gen2") ?? (Long("dotnet.gc.collections") is null ? null : 0),
            ThreadPoolThreads = Long("dotnet.thread_pool.thread.count"),
            ThreadPoolQueueLength = Long("dotnet.thread_pool.queue.length"),
            MaxDispatchDelaySeconds = maxDispatchDelay,
            ExceptionCount = exceptionCount,
            Handles = Long("androd.process.handles"),
            UptimeSeconds = Value("process.uptime"),
            DiskFreeBytes = Long("system.filesystem.usage:free"),
            DiskTotalBytes = Long("system.filesystem.limit"),
            DatabaseBytes = Long("androd.database.size"),
        };
    }

    private double? Value(string key) => _observed.TryGetValue(key, out double value) ? value : null;

    private long? Long(string key) => (long?)Value(key);
}
