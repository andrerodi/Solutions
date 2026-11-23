using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Application.DataTargets;
using AndRod.Solutions.Base.Telemetry;
using AndRod.Solutions.Domain.DataPoints;
using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.DataTargets.Mqtt;
using Ardalis.Result;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using MQTTnet;
using MQTTnet.Protocol;

namespace AndRod.Solutions.Infrastructure.Mqtt;

/// <summary>
/// Publishes each <see cref="DataPoint"/> as a JSON message to the topic of an <see cref="MqttDataTarget"/>.
/// The topic is composed of the configured <see cref="MqttTopicLevel"/>s, filled in per data point.
/// </summary>
internal sealed class MqttDataTargetPublisher : IDataTargetPublisher
{
    internal const int DEFAULT_PORT = 1883;
    internal const int DEFAULT_TLS_PORT = 8883;

    internal static readonly JsonSerializerOptions PayloadJsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        // Sensors report NaN/Infinity for bad readings; the web defaults would throw on them.
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    /// <summary>How long to wait after a failed reconnect before <see cref="PublishAsync"/> tries again.</summary>
    internal static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(5);

    private readonly MqttDataTarget _target;
    private readonly IMqttClient _client;
    private readonly MqttMetrics _metrics;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<MqttDataTargetPublisher> _logger;
    private readonly string _clientId;

    /// <summary>The target id as the metrics tag it is, formatted once instead of per data point.</summary>
    private readonly string _targetIdTag;
    private readonly SemaphoreSlim _connectGate = new(1, 1);

    /// <summary>
    /// Set by a successful <see cref="ConnectAsync"/> and cleared by <see cref="DisconnectAsync"/>: while set,
    /// a lost connection (e.g. a broker restart) is re-established by <see cref="PublishAsync"/>.
    /// </summary>
    private volatile bool _shouldBeConnected;

    /// <summary>When <see cref="PublishAsync"/> may next try to reconnect, in <see cref="Environment.TickCount64"/>.</summary>
    private long _nextReconnectAt;

    public MqttDataTargetPublisher(
        MqttDataTarget target,
        IMqttClient client,
        MqttMetrics metrics,
        TimeProvider timeProvider,
        ILogger<MqttDataTargetPublisher> logger
    )
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(metrics);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _target = target;
        _client = client;
        _metrics = metrics;
        _timeProvider = timeProvider;
        _logger = logger;
        _clientId = NewClientId(target.Id);
        _targetIdTag = target.Id.Value.ToString();
        _metrics.Track(this, _targetIdTag);
    }

    public DataTargetId TargetId => _target.Id;

    public bool IsConnected => _client.IsConnected;

    public async Task<Result> ConnectAsync(CancellationToken cancellationToken = default)
    {
        Result result = await ConnectCoreAsync(cancellationToken);

        if (result.IsSuccess)
        {
            _shouldBeConnected = true;
        }

        return result;
    }

    private async Task<Result> ConnectCoreAsync(CancellationToken cancellationToken)
    {
        // Serialized: MQTTnet does not allow a second ConnectAsync while one is in progress.
        await _connectGate.WaitAsync(cancellationToken);

        try
        {
            if (_client.IsConnected)
            {
                return Result.Success();
            }

            MqttClientConnectResult connectResult = await _client.ConnectAsync(
                BuildClientOptions(_target, _clientId),
                cancellationToken
            );

            if (connectResult.ResultCode != MqttClientConnectResultCode.Success)
            {
                return Result.Unavailable(
                    $"MQTT broker '{_target.Configuration.BrokerUrl}' rejected the connection: {connectResult.ResultCode} {connectResult.ReasonString}"
                );
            }

            return Result.Success();
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Could not connect to MQTT broker {BrokerUrl}.", _target.Configuration.BrokerUrl);

            return Result.Unavailable(
                $"Could not connect to MQTT broker '{_target.Configuration.BrokerUrl}': {ex.Message}"
            );
        }
        finally
        {
            _connectGate.Release();
        }
    }

    /// <summary>
    /// Reconnects if the connection was lost after a successful <see cref="ConnectAsync"/>, at most once per
    /// <see cref="ReconnectDelay"/> so a broker that is down does not slow every publish by a connect timeout.
    /// </summary>
    private async Task<bool> EnsureConnectedAsync(CancellationToken cancellationToken)
    {
        if (_client.IsConnected)
        {
            return true;
        }

        if (!_shouldBeConnected || Environment.TickCount64 < Interlocked.Read(ref _nextReconnectAt))
        {
            return false;
        }

        Interlocked.Exchange(ref _nextReconnectAt, Environment.TickCount64 + (long)ReconnectDelay.TotalMilliseconds);
        _logger.LogInformation("Reconnecting to MQTT broker {BrokerUrl}.", _target.Configuration.BrokerUrl);

        bool connected = (await ConnectCoreAsync(cancellationToken)).IsSuccess;
        _metrics.RecordReconnect(_targetIdTag, connected ? null : MqttMetrics.ERROR_NOT_CONNECTED);

        return connected;
    }

    public async Task<Result> PublishAsync(
        IReadOnlyCollection<DataPoint> dataPoints,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(dataPoints);

        if (!await EnsureConnectedAsync(cancellationToken))
        {
            _metrics.RecordFailed(_targetIdTag, dataPoints.Count, MqttMetrics.ERROR_NOT_CONNECTED);

            return Result.Unavailable("Not connected to the MQTT broker.");
        }

        // Published or dropped; the rest count as failed when publishing stops early.
        int handled = 0;

        foreach (DataPoint dataPoint in dataPoints)
        {
            string? topic = null;

            try
            {
                IReadOnlyList<MqttTopicLevel>? levels = TopicLevelsFor(dataPoint.Quality);

                if (levels is null)
                {
                    // Rejected and no topic for it: dropped. The route runner normally filters these already.
                    handled++;
                    continue;
                }

                // Inside the try: the value is an arbitrary object and may not be serializable.
                topic = RenderTopic(levels, dataPoint);
                MqttApplicationMessage message = BuildMessage(topic, dataPoint);

                long started = _timeProvider.GetTimestamp();
                MqttClientPublishResult publishResult = await _client.PublishAsync(message, cancellationToken);

                if (!publishResult.IsSuccess)
                {
                    // This one and all after it, which are not attempted.
                    _metrics.RecordFailed(
                        _targetIdTag,
                        dataPoints.Count - handled,
                        publishResult.ReasonCode.ToString()
                    );

                    return Result.Unavailable(
                        $"MQTT broker rejected the message for '{dataPoint.Path}': {publishResult.ReasonCode} {publishResult.ReasonString}"
                    );
                }

                DateTimeOffset acknowledgedAt = _timeProvider.GetUtcNow();
                _metrics.RecordPublished(
                    _targetIdTag,
                    _timeProvider.GetElapsedTime(started),
                    acknowledgedAt - dataPoint.ReceivedTimestamp,
                    acknowledgedAt - dataPoint.SourceTimestamp
                );
                handled++;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                _metrics.RecordFailed(_targetIdTag, dataPoints.Count - handled, MetricConventions.ErrorType(ex));
                _logger.LogWarning(ex, "Could not publish {Path} to MQTT topic {Topic}.", dataPoint.Path, topic);

                return Result.Unavailable($"Could not publish '{dataPoint.Path}' to MQTT: {ex.Message}");
            }
        }

        return Result.Success();
    }

    /// <summary>
    /// The topic for a value of <paramref name="quality"/>: the normal one if it meets the minimum quality, otherwise
    /// the rejected values' topic, or <c>null</c> if rejected values are dropped.
    /// </summary>
    private IReadOnlyList<MqttTopicLevel>? TopicLevelsFor(DataQuality quality)
    {
        MqttDataTargetConfiguration configuration = _target.Configuration;

        if (configuration.Accepts(quality))
        {
            return configuration.TopicLevels;
        }

        return configuration.PublishesRejectedValues ? configuration.RejectedTopicLevels : null;
    }

    /// <summary>Sends an MQTT ping, which the broker must answer, over the open connection.</summary>
    public async Task<HealthCheckResult> CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        string brokerUrl = _target.Configuration.BrokerUrl.ToString();

        if (!_client.IsConnected)
        {
            return HealthCheckResult.Unhealthy($"Not connected to MQTT broker '{brokerUrl}'.");
        }

        try
        {
            await _client.PingAsync(cancellationToken);

            return HealthCheckResult.Healthy($"MQTT broker '{brokerUrl}' answers.");
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy($"MQTT broker '{brokerUrl}' does not answer: {ex.Message}", ex);
        }
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        // Also when not connected right now: stops PublishAsync from reconnecting.
        _shouldBeConnected = false;

        if (!_client.IsConnected)
        {
            return;
        }

        await _client.DisconnectAsync(new MqttClientDisconnectOptions(), cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        _metrics.Untrack(this);

        try
        {
            await DisconnectAsync();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Ignoring error while disconnecting from the MQTT broker on dispose.");
        }

        _client.Dispose();
        _connectGate.Dispose();
    }

    /// <summary>
    /// A client id unique per publisher instance. A fixed id per target would let a second publisher for the
    /// same target (another app instance, or a replacement created before the old one is disposed) take over
    /// the session, and the broker would disconnect the first one.
    /// </summary>
    internal static string NewClientId(DataTargetId targetId) =>
        $"androd-{targetId}-{Guid.NewGuid().ToString("N")[..8]}";

    internal static MqttClientOptions BuildClientOptions(MqttDataTarget target, string clientId)
    {
        Uri brokerUrl = target.Configuration.BrokerUrl;
        bool useTls = brokerUrl.Scheme == MqttDataTargetConfiguration.UriSchemeMqtts;
        int port =
            brokerUrl.IsDefaultPort || brokerUrl.Port < 0
                ? useTls
                    ? DEFAULT_TLS_PORT
                    : DEFAULT_PORT
                : brokerUrl.Port;

        return new MqttClientOptionsBuilder()
            .WithTcpServer(brokerUrl.Host, port)
            .WithTlsOptions(tls => tls.UseTls(useTls))
            .WithClientId(clientId)
            .Build();
    }

    /// <summary>
    /// Joins <paramref name="levels"/> with <c>/</c>, filling in each per-value level from
    /// <paramref name="dataPoint"/> and escaping it so it stays a single level.
    /// </summary>
    internal static string RenderTopic(IReadOnlyList<MqttTopicLevel> levels, DataPoint dataPoint)
    {
        return string.Join(
            MqttDataTargetConfiguration.TopicLevelSeparator,
            levels.Select(level =>
                level.Kind switch
                {
                    MqttTopicLevelKind.Text => level.Text,
                    MqttTopicLevelKind.SourceId => dataPoint.SourceId.Value.ToString(),
                    MqttTopicLevelKind.VariableId => dataPoint.VariableId.Value.ToString(),
                    MqttTopicLevelKind.Path => EscapeTopicLevel(dataPoint.Path),
                    MqttTopicLevelKind.VariableName => EscapeTopicLevel(dataPoint.VariableName),
                    MqttTopicLevelKind.SourceName => EscapeTopicLevel(dataPoint.SourceName),
                    _ => throw new InvalidOperationException($"Unknown MQTT topic level kind '{level.Kind}'."),
                }
            )
        );
    }

    /// <summary>
    /// Percent-encodes the characters that would change the meaning of a topic: the level separator <c>/</c>,
    /// the wildcards <c>+</c> and <c>#</c> (not allowed when publishing) and <c>NUL</c>. <c>%</c> itself is
    /// encoded too, so the encoding is reversible: different values never end up in the same topic level.
    /// </summary>
    /// <example><c>Line1/Motor</c> becomes <c>Line1%2FMotor</c>, <c>Line1_Motor</c> stays as it is.</example>
    internal static string EscapeTopicLevel(string value)
    {
        int first = value.AsSpan().IndexOfAny(TopicEscapedChars);

        if (first < 0)
        {
            return value;
        }

        StringBuilder builder = new(value.Length + 8);
        builder.Append(value, 0, first);

        for (int i = first; i < value.Length; i++)
        {
            char c = value[i];

            if (TopicEscapedChars.Contains(c))
            {
                builder.Append('%').Append(((int)c).ToString("X2", CultureInfo.InvariantCulture));
            }
            else
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    private static readonly SearchValues<char> TopicEscapedChars = SearchValues.Create("%/+#\0");

    internal static MqttApplicationMessage BuildMessage(string topic, DataPoint dataPoint)
    {
        return new MqttApplicationMessageBuilder()
            .WithTopic(topic)
            .WithPayload(JsonSerializer.SerializeToUtf8Bytes(dataPoint, PayloadJsonOptions))
            .WithContentType("application/json")
            .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
            .Build();
    }
}
