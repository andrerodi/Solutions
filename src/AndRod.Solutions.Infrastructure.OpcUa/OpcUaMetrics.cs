using System.Diagnostics.Metrics;
using AndRod.Solutions.Application.DataPoints;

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

    /// <summary>Why an operation failed; the OpenTelemetry semantic convention <c>error.type</c>.</summary>
    public const string TAG_ERROR_TYPE = "error.type";

    public const string MODE_SUBSCRIBE = "subscribe";
    public const string MODE_READ = "read";

    /// <summary>Bucket boundaries in seconds; the SDK's default buckets are meant for milliseconds.</summary>
    private static readonly InstrumentAdvice<double> DurationAdvice = new()
    {
        HistogramBucketBoundaries = [0.001, 0.0025, 0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10, 30, 60],
    };

    private readonly Meter _meter;
    private readonly Counter<long> _received;
    private readonly Counter<long> _dropped;
    private readonly Counter<long> _monitoredItemsRejected;
    private readonly Counter<long> _serverSessionChanges;
    private readonly Counter<long> _sessionsOutdated;
    private readonly Histogram<double> _connectDuration;
    private readonly Histogram<double> _readDuration;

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
            DurationAdvice
        );
        _readDuration = _meter.CreateHistogram(
            "androd.opcua.read.duration",
            "s",
            "How long reading all variables of a data source took; failed reads carry error.type.",
            tags: null,
            DurationAdvice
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

    public void RecordReceived(string sourceId, DataQuality quality, string mode)
    {
        _received.Add(1, new(TAG_SOURCE_ID, sourceId), new(TAG_QUALITY, QualityTag(quality)), new(TAG_MODE, mode));
    }

    public void RecordDropped(string sourceId) => _dropped.Add(1, new KeyValuePair<string, object?>(TAG_SOURCE_ID, sourceId));

    public void RecordMonitoredItemRejected(string sourceId) =>
        _monitoredItemsRejected.Add(1, new KeyValuePair<string, object?>(TAG_SOURCE_ID, sourceId));

    public void RecordServerSessionChange(string endpoint) =>
        _serverSessionChanges.Add(1, new KeyValuePair<string, object?>(TAG_ENDPOINT, endpoint));

    public void RecordSessionOutdated(string endpoint) =>
        _sessionsOutdated.Add(1, new KeyValuePair<string, object?>(TAG_ENDPOINT, endpoint));

    public void RecordConnect(string endpoint, TimeSpan duration, Exception? error)
    {
        KeyValuePair<string, object?> tag = new(TAG_ENDPOINT, endpoint);

        if (error is null)
        {
            _connectDuration.Record(duration.TotalSeconds, tag);
        }
        else
        {
            _connectDuration.Record(duration.TotalSeconds, tag, new(TAG_ERROR_TYPE, ErrorType(error)));
        }
    }

    public void RecordRead(string sourceId, TimeSpan duration, Exception? error)
    {
        KeyValuePair<string, object?> tag = new(TAG_SOURCE_ID, sourceId);

        if (error is null)
        {
            _readDuration.Record(duration.TotalSeconds, tag);
        }
        else
        {
            _readDuration.Record(duration.TotalSeconds, tag, new(TAG_ERROR_TYPE, ErrorType(error)));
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

    private static string ErrorType(Exception error) => error.GetType().FullName ?? error.GetType().Name;
}