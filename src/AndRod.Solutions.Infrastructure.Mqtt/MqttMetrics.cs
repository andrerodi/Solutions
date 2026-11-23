using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;
using AndRod.Solutions.Base.Telemetry;

namespace AndRod.Solutions.Infrastructure.Mqtt;

/// <summary>
/// The metrics of the MQTT publishers, under the meter <see cref="METER_NAME"/>. Registered as a singleton, shared
/// by all publishers.
/// </summary>
/// <remarks>
/// Tagged per data target (<see cref="TAG_TARGET_ID"/>), never per variable or topic: those can number in the
/// thousands, and every distinct tag value is a separate time series in the metrics backend.
/// </remarks>
internal sealed class MqttMetrics
{
    public const string METER_NAME = "AndRod.Solutions.Mqtt";

    public const string TAG_TARGET_ID = "androd.data_target.id";

    public const string ERROR_NOT_CONNECTED = "not_connected";

    private readonly Counter<long> _published;
    private readonly Counter<long> _failed;
    private readonly Counter<long> _reconnects;
    private readonly Histogram<double> _publishDuration;
    private readonly Histogram<double> _latency;
    private readonly Histogram<double> _age;

    /// <summary>
    /// The live publishers, for <c>androd.mqtt.connections</c>. Weak, so a publisher that is never disposed (and so
    /// never untracked) is still collected instead of being kept alive by this singleton.
    /// </summary>
    private readonly ConditionalWeakTable<MqttDataTargetPublisher, string> _publishers = [];

    public MqttMetrics(IMeterFactory meterFactory)
    {
        ArgumentNullException.ThrowIfNull(meterFactory);

        Meter meter = meterFactory.Create(METER_NAME);

        _published = meter.CreateCounter<long>(
            "androd.mqtt.datapoints.published",
            "{datapoint}",
            "Data points the MQTT broker acknowledged."
        );
        _failed = meter.CreateCounter<long>(
            "androd.mqtt.datapoints.failed",
            "{datapoint}",
            "Data points that were not published, because the broker was not connected, rejected the message or an error occurred."
        );
        _reconnects = meter.CreateCounter<long>(
            "androd.mqtt.reconnects",
            "{reconnect}",
            "Attempts to re-establish a lost connection to the MQTT broker; failed attempts carry error.type."
        );
        _publishDuration = meter.CreateHistogram(
            "androd.mqtt.publish.duration",
            "s",
            "How long publishing one message took, until the broker acknowledged it.",
            tags: null,
            MetricConventions.DurationAdvice
        );
        _latency = meter.CreateHistogram(
            "androd.mqtt.datapoint.latency",
            "s",
            "From receiving a data point from its source until the broker acknowledged it: the latency added by this system.",
            tags: null,
            MetricConventions.DurationAdvice
        );
        _age = meter.CreateHistogram(
            "androd.mqtt.datapoint.age",
            "s",
            "From the source timestamp of a data point until the broker acknowledged it. Includes any clock difference between the source and this system.",
            tags: null,
            MetricConventions.DurationAdvice
        );
        meter.CreateObservableUpDownCounter(
            "androd.mqtt.connections",
            ObserveConnections,
            "{connection}",
            "Publishers currently connected to their MQTT broker."
        );
    }

    /// <summary>Counts <paramref name="publisher"/> in <c>androd.mqtt.connections</c> until <see cref="Untrack"/>.</summary>
    public void Track(MqttDataTargetPublisher publisher, string targetId) =>
        _publishers.AddOrUpdate(publisher, targetId);

    public void Untrack(MqttDataTargetPublisher publisher) => _publishers.Remove(publisher);

    public void RecordPublished(string targetId, TimeSpan duration, TimeSpan latency, TimeSpan age)
    {
        KeyValuePair<string, object?> target = new(TAG_TARGET_ID, targetId);

        _published.Add(1, target);
        _publishDuration.Record(duration.TotalSeconds, target);
        _latency.Record(latency.TotalSeconds, target);
        // A source clock ahead of this one would make it negative.
        _age.Record(Math.Max(age.TotalSeconds, 0), target);
    }

    public void RecordFailed(string targetId, int count, string errorType)
    {
        if (count > 0)
        {
            _failed.Add(count, new(TAG_TARGET_ID, targetId), new(MetricConventions.TAG_ERROR_TYPE, errorType));
        }
    }

    public void RecordReconnect(string targetId, string? errorType) =>
        _reconnects.AddWithErrorType(1, new(TAG_TARGET_ID, targetId), errorType);

    /// <summary>Per target: more than one publisher can exist for a target while one replaces another.</summary>
    private IEnumerable<Measurement<int>> ObserveConnections()
    {
        return _publishers
            .GroupBy(entry => entry.Value)
            .Select(group => new Measurement<int>(
                group.Count(entry => entry.Key.IsConnected),
                new KeyValuePair<string, object?>(TAG_TARGET_ID, group.Key)
            ));
    }
}
