using System.Text.Json;
using System.Text.Json.Serialization;
using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Application.DataTargets;
using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.DataTargets.Mqtt;
using Ardalis.Result;
using Microsoft.Extensions.Logging;
using MQTTnet;
using MQTTnet.Protocol;

namespace AndRod.Solutions.Infrastructure.Mqtt;

/// <summary>
/// Publishes each <see cref="DataPoint"/> as a JSON message to the topic of an <see cref="MqttDataTarget"/>.
/// </summary>
internal sealed class MqttDataTargetPublisher : IDataTargetPublisher
{
    internal const int DEFAULT_PORT = 1883;
    internal const int DEFAULT_TLS_PORT = 8883;

    internal static readonly JsonSerializerOptions PayloadJsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly MqttDataTarget _target;
    private readonly IMqttClient _client;
    private readonly ILogger<MqttDataTargetPublisher> _logger;

    public MqttDataTargetPublisher(
        MqttDataTarget target,
        IMqttClient client,
        ILogger<MqttDataTargetPublisher> logger
    )
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(logger);

        _target = target;
        _client = client;
        _logger = logger;
    }

    public DataTargetId TargetId => _target.Id;

    public bool IsConnected => _client.IsConnected;

    public async Task<Result> ConnectAsync(CancellationToken cancellationToken = default)
    {
        if (_client.IsConnected)
        {
            return Result.Success();
        }

        MqttClientOptions options = BuildClientOptions(_target);

        try
        {
            MqttClientConnectResult connectResult = await _client.ConnectAsync(options, cancellationToken);

            if (connectResult.ResultCode != MqttClientConnectResultCode.Success)
            {
                return Result.Unavailable(
                    $"MQTT broker '{_target.Configuration.BrokerUrl}' rejected the connection: {connectResult.ResultCode} {connectResult.ReasonString}"
                );
            }

            return Result.Success();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Could not connect to MQTT broker {BrokerUrl}.", _target.Configuration.BrokerUrl);

            return Result.Unavailable(
                $"Could not connect to MQTT broker '{_target.Configuration.BrokerUrl}': {ex.Message}"
            );
        }
    }

    public async Task<Result> PublishAsync(
        IReadOnlyCollection<DataPoint> dataPoints,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(dataPoints);

        if (!_client.IsConnected)
        {
            return Result.Unavailable("Not connected to the MQTT broker.");
        }

        foreach (DataPoint dataPoint in dataPoints)
        {
            MqttApplicationMessage message = BuildMessage(_target.Configuration.Topic, dataPoint);

            try
            {
                MqttClientPublishResult publishResult = await _client.PublishAsync(message, cancellationToken);

                if (!publishResult.IsSuccess)
                {
                    return Result.Unavailable(
                        $"MQTT broker rejected the message for '{dataPoint.Path}': {publishResult.ReasonCode} {publishResult.ReasonString}"
                    );
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Could not publish {Path} to MQTT topic {Topic}.", dataPoint.Path, message.Topic);

                return Result.Unavailable($"Could not publish '{dataPoint.Path}' to MQTT: {ex.Message}");
            }
        }

        return Result.Success();
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        if (!_client.IsConnected)
        {
            return;
        }

        await _client.DisconnectAsync(new MqttClientDisconnectOptions(), cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await DisconnectAsync();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Ignoring error while disconnecting from the MQTT broker on dispose.");
        }

        _client.Dispose();
    }

    internal static MqttClientOptions BuildClientOptions(MqttDataTarget target)
    {
        Uri brokerUrl = target.Configuration.BrokerUrl;
        bool useTls = brokerUrl.Scheme == MqttDataTargetConfiguration.UriSchemeMqtts;
        int port = brokerUrl.IsDefaultPort || brokerUrl.Port < 0
            ? useTls ? DEFAULT_TLS_PORT : DEFAULT_PORT
            : brokerUrl.Port;

        return new MqttClientOptionsBuilder()
            .WithTcpServer(brokerUrl.Host, port)
            .WithTlsOptions(tls => tls.UseTls(useTls))
            .WithClientId($"androd-{target.Id}")
            .Build();
    }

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
