using System.Diagnostics.Metrics;
using AndRod.Solutions.Base.Telemetry;
using AndRod.Solutions.Domain.DataPoints;
using AndRod.Solutions.Infrastructure.S7Plus.Health;

namespace AndRod.Solutions.Infrastructure.S7Plus;

/// <summary>
/// The metrics of the S7comm-Plus pollers and connectors, under the meter <see cref="METER_NAME"/>. Registered as a
/// singleton, shared by all pollers.
/// </summary>
/// <remarks>
/// Tagged per PLC (<see cref="TAG_HOST"/>) or data source (<see cref="TAG_SOURCE_ID"/>), never per variable: those can
/// number in the thousands, and every distinct tag value is a separate time series in the metrics backend.
/// </remarks>
internal sealed class S7PlusMetrics
{
    public const string METER_NAME = "AndRod.Solutions.S7Plus";

    public const string TAG_SOURCE_ID = "androd.data_source.id";
    public const string TAG_HOST = "androd.s7plus.host";

    /// <summary>How a read's refresh period relates to the source's intervals: on_time, near or late.</summary>
    public const string TAG_READ_CLASS = "androd.s7plus.read_class";

    public const string TAG_QUALITY = "androd.data_point.quality";

    private readonly Counter<long> _received;

    private readonly Histogram<double> _passDuration;
    private readonly Gauge<int> _polledTags;
    private readonly Histogram<double> _refreshPeriod;
    private readonly Counter<long> _lateReads;
    private readonly Histogram<double> _connectDuration;

    public S7PlusMetrics(IMeterFactory meterFactory)
    {
        ArgumentNullException.ThrowIfNull(meterFactory);

        Meter meter = meterFactory.Create(METER_NAME);

        _received = meter.CreateCounter<long>(
            "androd.s7plus.datapoints.received",
            "{datapoint}",
            "Data points handed to the readers of a data source: one per variable whose value or quality changed, by quality."
        );

        _passDuration = meter.CreateHistogram(
            "androd.s7plus.pass.duration",
            "s",
            "How long one read pass of a PLC took: the tags of every data source that was due, read together.",
            tags: null,
            MetricConventions.DurationAdvice
        );
        _polledTags = meter.CreateGauge<int>(
            "androd.s7plus.pass.tags",
            "{tag}",
            "Tags read in the latest read pass of a PLC."
        );
        _refreshPeriod = meter.CreateHistogram(
            "androd.s7plus.refresh_period",
            "s",
            "Time between two completed reads of a data source's variables, by how it compares to its intervals.",
            tags: null,
            MetricConventions.DurationAdvice
        );
        _lateReads = meter.CreateCounter<long>(
            "androd.s7plus.reads.late",
            "{read}",
            "Reads of a data source that came later than its max poll interval."
        );
        _connectDuration = meter.CreateHistogram(
            "androd.s7plus.connect.duration",
            "s",
            "How long connecting to a PLC took; failed attempts carry error.type.",
            tags: null,
            MetricConventions.DurationAdvice
        );
    }

    /// <summary>Counts <paramref name="count"/> data points of <paramref name="quality"/> handed out for a data source.</summary>
    public void RecordReceived(string sourceId, DataQuality quality, int count)
    {
        if (count > 0)
        {
            _received.Add(
                count,
                new KeyValuePair<string, object?>(TAG_SOURCE_ID, sourceId),
                new KeyValuePair<string, object?>(TAG_QUALITY, QualityTag(quality))
            );
        }
    }

    public void RecordPass(string host, TimeSpan duration, int tagCount)
    {
        KeyValuePair<string, object?> tag = new(TAG_HOST, host);
        _passDuration.Record(duration.TotalSeconds, tag);
        _polledTags.Record(tagCount, tag);
    }

    public void RecordRefresh(string sourceId, TimeSpan period, ReadClass readClass) =>
        _refreshPeriod.Record(
            period.TotalSeconds,
            new KeyValuePair<string, object?>(TAG_SOURCE_ID, sourceId),
            new KeyValuePair<string, object?>(TAG_READ_CLASS, ReadClassTag(readClass))
        );

    public void RecordLateRead(string sourceId) =>
        _lateReads.Add(1, new KeyValuePair<string, object?>(TAG_SOURCE_ID, sourceId));

    public void RecordConnect(string host, TimeSpan duration, Exception? error) =>
        _connectDuration.RecordSeconds(
            duration,
            new(TAG_HOST, host),
            error is null ? null : MetricConventions.ErrorType(error)
        );

    /// <summary>Constant strings, so tagging allocates nothing; the same values as the OPC UA meter.</summary>
    private static string QualityTag(DataQuality quality) =>
        quality switch
        {
            DataQuality.Good => "good",
            DataQuality.Uncertain => "uncertain",
            DataQuality.Bad => "bad",
            _ => "unknown",
        };

    /// <summary>Constant strings, so tagging allocates nothing.</summary>
    private static string ReadClassTag(ReadClass readClass) =>
        readClass switch
        {
            ReadClass.OnTime => "on_time",
            ReadClass.Near => "near",
            _ => "late",
        };
}
