using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using AndRod.Solutions.Base.Telemetry;
using AndRod.Solutions.Domain.DataPoints;

namespace AndRod.Solutions.Infrastructure.OpcUa;

/// <summary>
/// The metrics of the OPC UA connectors and sessions, under the meter <see cref="METER_NAME"/>. Registered as a
/// singleton, shared by all connectors.
/// </summary>
/// <remarks>
/// Tagged per data source (<see cref="TAG_SOURCE_ID"/>) or server (<see cref="TAG_ENDPOINT"/>), never per variable:
/// those can number in the thousands, and every distinct tag value is a separate time series in the metrics backend.
/// </remarks>
internal sealed class OpcUaMetrics
{
    public const string METER_NAME = "AndRod.Solutions.OpcUa";

    public const string TAG_SOURCE_ID = "androd.data_source.id";
    public const string TAG_QUALITY = "androd.data_point.quality";

    /// <summary>How a data point was obtained: <see cref="MODE_SUBSCRIBE"/> or <see cref="MODE_READ"/>.</summary>
    public const string TAG_MODE = "androd.opcua.mode";
    public const string TAG_ENDPOINT = "androd.opcua.endpoint";

    public const string MODE_SUBSCRIBE = "subscribe";
    public const string MODE_READ = "read";

    private readonly Meter _meter;
    private readonly Counter<long> _received;
    private readonly Counter<long> _dropped;
    private readonly Counter<long> _monitoredItemsRejected;
    private readonly Counter<long> _serverSessionChanges;
    private readonly Counter<long> _sessionsOutdated;
    private readonly Histogram<double> _connectDuration;
    private readonly Histogram<double> _readDuration;

    /// <summary>The running subscriptions reported by <c>androd.opcua.monitored_items</c>; see <see cref="TrackMonitoredItems"/>.</summary>
    private readonly ConcurrentDictionary<object, (string SourceId, Func<int> Count)> _monitoredItems = new();

    public OpcUaMetrics(IMeterFactory meterFactory)
    {
        ArgumentNullException.ThrowIfNull(meterFactory);

        _meter = meterFactory.Create(METER_NAME);

        _received = _meter.CreateCounter<long>(
            "androd.opcua.datapoints.received",
            "{datapoint}",
            "Data points received from OPC UA servers, by quality and whether subscribed or read."
        );
        _dropped = _meter.CreateCounter<long>(
            "androd.opcua.datapoints.dropped",
            "{datapoint}",
            "Subscribed data points dropped because the reader fell more than the buffer size behind."
        );
        _monitoredItemsRejected = _meter.CreateCounter<long>(
            "androd.opcua.monitored_items.rejected",
            "{item}",
            "Variables that could not be monitored, e.g. because the node no longer exists on the server."
        );
        _serverSessionChanges = _meter.CreateCounter<long>(
            "androd.opcua.session.server_session_changes",
            "{change}",
            "Times the server session behind a client session was replaced, e.g. after a connection loss or server restart."
        );
        _sessionsOutdated = _meter.CreateCounter<long>(
            "androd.opcua.session.outdated",
            "{session}",
            "Sessions replaced by a new one because the server's data types or namespaces changed."
        );
        _connectDuration = _meter.CreateHistogram(
            "androd.opcua.session.connect.duration",
            "s",
            "How long opening a session took, including loading the server's data types; failed attempts carry error.type.",
            tags: null,
            MetricConventions.DurationAdvice
        );
        _readDuration = _meter.CreateHistogram(
            "androd.opcua.read.duration",
            "s",
            "How long reading all variables of a data source took; failed reads carry error.type.",
            tags: null,
            MetricConventions.DurationAdvice
        );
        _meter.CreateObservableGauge(
            "androd.opcua.monitored_items",
            ObserveMonitoredItems,
            "{item}",
            "Variables the OPC UA server accepted to monitor, by data source."
        );
    }

    /// <summary>Reports <paramref name="count"/> as <c>androd.opcua.sessions</c>: the sessions open or opening.</summary>
    public void ObserveSessions(Func<int> count)
    {
        _meter.CreateObservableUpDownCounter(
            "androd.opcua.sessions",
            count,
            "{session}",
            "OPC UA sessions open or opening, each shared by all data sources of one server."
        );
    }

    /// <summary>
    /// Reports <paramref name="count"/> as <c>androd.opcua.monitored_items</c> for the data source
    /// <paramref name="sourceId"/>, until the returned registration is disposed.
    /// </summary>
    /// <remarks>
    /// One registration per subscription rather than an instrument per connector: connectors come and go, and the
    /// meter would keep every instrument, and the connector its callback holds, alive.
    /// </remarks>
    public IDisposable TrackMonitoredItems(string sourceId, Func<int> count)
    {
        ArgumentNullException.ThrowIfNull(sourceId);
        ArgumentNullException.ThrowIfNull(count);

        // A token rather than the source id: when a subscription moves to a new session, the old one may unregister
        // after the new one registered.
        object key = new();
        _monitoredItems[key] = (sourceId, count);

        return new Registration(_monitoredItems, key);
    }

    public void RecordReceived(string sourceId, DataQuality quality, string mode)
    {
        _received.Add(1, new(TAG_SOURCE_ID, sourceId), new(TAG_QUALITY, QualityTag(quality)), new(TAG_MODE, mode));
    }

    public void RecordDropped(string sourceId) =>
        _dropped.Add(1, new KeyValuePair<string, object?>(TAG_SOURCE_ID, sourceId));

    public void RecordMonitoredItemRejected(string sourceId) =>
        _monitoredItemsRejected.Add(1, new KeyValuePair<string, object?>(TAG_SOURCE_ID, sourceId));

    public void RecordServerSessionChange(string endpoint) =>
        _serverSessionChanges.Add(1, new KeyValuePair<string, object?>(TAG_ENDPOINT, endpoint));

    public void RecordSessionOutdated(string endpoint) =>
        _sessionsOutdated.Add(1, new KeyValuePair<string, object?>(TAG_ENDPOINT, endpoint));

    public void RecordConnect(string endpoint, TimeSpan duration, Exception? error) =>
        _connectDuration.RecordSeconds(duration, new(TAG_ENDPOINT, endpoint), ErrorType(error));

    public void RecordRead(string sourceId, TimeSpan duration, Exception? error) =>
        _readDuration.RecordSeconds(duration, new(TAG_SOURCE_ID, sourceId), ErrorType(error));

    private IEnumerable<Measurement<int>> ObserveMonitoredItems()
    {
        foreach ((string sourceId, Func<int> count) in _monitoredItems.Values)
        {
            yield return new Measurement<int>(count(), new KeyValuePair<string, object?>(TAG_SOURCE_ID, sourceId));
        }
    }

    /// <summary>Constant strings, so tagging a data point allocates nothing.</summary>
    private static string QualityTag(DataQuality quality) =>
        quality switch
        {
            DataQuality.Good => "good",
            DataQuality.Uncertain => "uncertain",
            DataQuality.Bad => "bad",
            _ => "unknown",
        };

    private static string? ErrorType(Exception? error) => error is null ? null : MetricConventions.ErrorType(error);

    private sealed class Registration(
        ConcurrentDictionary<object, (string SourceId, Func<int> Count)> registrations,
        object key
    ) : IDisposable
    {
        public void Dispose() => registrations.TryRemove(key, out _);
    }
}
