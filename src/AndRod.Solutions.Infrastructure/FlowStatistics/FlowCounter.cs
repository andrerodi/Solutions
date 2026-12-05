using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Hosting;

namespace AndRod.Solutions.Infrastructure.FlowStatistics;

/// <summary>What a <see cref="FlowCount"/> counts.</summary>
public enum FlowPart
{
    /// <summary>Data points received from a data source.</summary>
    Source,

    /// <summary>Data points a route forwarded from its sources.</summary>
    Route,

    /// <summary>Data points published to a data target, and those that failed.</summary>
    Target,
}

/// <summary>The data points of one source, route or target since the app started.</summary>
/// <param name="Total">Received, forwarded or published.</param>
/// <param name="Failed">That could not be published; always 0 for sources and routes.</param>
/// <param name="Rate">Of <paramref name="Total"/> per second, over the last <see cref="FlowCounter.RateWindow"/>.</param>
public sealed record FlowCount(long Total, long Failed, double Rate);

/// <summary>
/// Counts the data points of every source, route and target since the app started, with their current rate, for
/// the nodes page. Registered as a singleton.
/// </summary>
/// <remarks>
/// Listens to the same counters the OpenTelemetry exporter does (<c>androd.*.datapoints.*</c>), so the page and the
/// exported metrics never disagree; nothing is counted twice. The counts are lost on restart.
/// </remarks>
public sealed class FlowCounter : BackgroundService
{
    /// <summary>How often the rates are updated and <see cref="Updated"/> is raised.</summary>
    internal static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);

    /// <summary>The time a rate is averaged over.</summary>
    public static readonly TimeSpan RateWindow = TimeSpan.FromSeconds(5);

    private const string METER_PREFIX = "AndRod.Solutions.";
    private const string TAG_SOURCE_ID = "androd.data_source.id";
    private const string TAG_ROUTE_ID = "androd.route.id";
    private const string TAG_TARGET_ID = "androd.data_target.id";

    /// <summary>The counters listened to, by instrument name.</summary>
    private static readonly Dictionary<string, (FlowPart Part, string IdTag, bool Failed)> Counters = new()
    {
        ["androd.opcua.datapoints.received"] = (FlowPart.Source, TAG_SOURCE_ID, false),
        ["androd.s7plus.datapoints.received"] = (FlowPart.Source, TAG_SOURCE_ID, false),
        ["androd.route.datapoints.forwarded"] = (FlowPart.Route, TAG_ROUTE_ID, false),
        ["androd.mqtt.datapoints.published"] = (FlowPart.Target, TAG_TARGET_ID, false),
        ["androd.mqtt.datapoints.failed"] = (FlowPart.Target, TAG_TARGET_ID, true),
    };

    private readonly TimeProvider _time;
    private readonly MeterListener _listener = new();

    /// <summary>Keyed by the id as tagged: the lowercase string of the Guid.</summary>
    private readonly ConcurrentDictionary<(FlowPart Part, string Id), Tally> _tallies = new();

    public FlowCounter(TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);

        _time = time;

        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name.StartsWith(METER_PREFIX, StringComparison.Ordinal) && Counters.ContainsKey(instrument.Name))
            {
                listener.EnableMeasurementEvents(instrument, Counters[instrument.Name]);
            }
        };
        _listener.SetMeasurementEventCallback<long>(OnMeasurement);
        _listener.Start();
    }

    /// <summary>Raised on the counter's thread when a count or rate changed, at most once per <see cref="Interval"/>.</summary>
    public event Action? Updated;

    /// <summary>The count of the source, route or target with the id <paramref name="id"/>; <c>null</c> if none yet.</summary>
    public FlowCount? Find(FlowPart part, Guid id) =>
        _tallies.TryGetValue((part, id.ToString()), out Tally? tally) ? tally.Published : null;

    public override void Dispose()
    {
        _listener.Dispose();
        base.Dispose();
    }

    /// <summary>Updates the rates and publishes the new counts; raises <see cref="Updated"/> if any changed.</summary>
    /// <remarks>Never called concurrently with itself: by the background loop, or by tests.</remarks>
    internal void Update()
    {
        long now = _time.GetTimestamp();
        bool changed = false;

        foreach (Tally tally in _tallies.Values)
        {
            changed |= tally.Update(now, _time);
        }

        if (changed)
        {
            Updated?.Invoke();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(Interval, _time);

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                Update();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host is stopping.
        }
    }

    private void OnMeasurement(
        Instrument instrument,
        long value,
        ReadOnlySpan<KeyValuePair<string, object?>> tags,
        object? state
    )
    {
        (FlowPart part, string idTag, bool failed) = ((FlowPart, string, bool))state!;

        foreach (KeyValuePair<string, object?> tag in tags)
        {
            if (tag.Key == idTag && tag.Value is string id)
            {
                _tallies.GetOrAdd((part, id), _ => new Tally(_time.GetTimestamp())).Add(value, failed);
                return;
            }
        }
    }

    /// <summary>The counts of one source, route or target.</summary>
    /// <param name="createdAt">When the first data point was counted; the rate starts there, from 0.</param>
    private sealed class Tally(long createdAt)
    {
        private long _total;
        private long _failed;

        /// <summary>Timestamps and totals of the last updates, oldest first; only touched by <see cref="Update"/>.</summary>
        private readonly Queue<(long Timestamp, long Total)> _history = new([(createdAt, 0)]);

        private FlowCount? _published;

        public FlowCount? Published => Volatile.Read(ref _published);

        public void Add(long value, bool failed)
        {
            if (failed)
            {
                Interlocked.Add(ref _failed, value);
            }
            else
            {
                Interlocked.Add(ref _total, value);
            }
        }

        /// <returns>Whether the published count changed.</returns>
        public bool Update(long now, TimeProvider time)
        {
            long total = Interlocked.Read(ref _total);
            long failed = Interlocked.Read(ref _failed);

            _history.Enqueue((now, total));

            // Keeps the newest entry that is at least a window old, as the start of the window.
            while (_history.Count > 1 && time.GetElapsedTime(_history.ElementAt(1).Timestamp, now) >= RateWindow)
            {
                _history.Dequeue();
            }

            (long startedAt, long startTotal) = _history.Peek();
            double seconds = time.GetElapsedTime(startedAt, now).TotalSeconds;
            double rate = seconds > 0 ? (total - startTotal) / seconds : 0;

            FlowCount count = new(total, failed, rate);

            if (count == _published)
            {
                return false;
            }

            Volatile.Write(ref _published, count);
            return true;
        }
    }
}
