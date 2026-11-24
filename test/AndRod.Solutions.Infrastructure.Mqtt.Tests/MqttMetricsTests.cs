using System.Diagnostics.Metrics;
using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Base.Telemetry;
using AndRod.Solutions.Domain.DataPoints;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataTargets.Mqtt;
using Ardalis.Result;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using MQTTnet;
using NSubstitute;

namespace AndRod.Solutions.Infrastructure.Mqtt.Tests;

/// <summary>The metrics <see cref="MqttDataTargetPublisher"/> records, with a substitute MQTT client.</summary>
public sealed class MqttMetricsTests : IDisposable
{
    private static readonly DataPoint DataPoint = new(
        DataSourceId.New(),
        "Press-01",
        DataSourceVariableId.New(),
        "Machine1/Temperature",
        "ns=2;s=Machine1.Temperature",
        73.4,
        new DateTimeOffset(2026, 11, 18, 10, 42, 1, TimeSpan.Zero),
        new DateTimeOffset(2026, 11, 18, 10, 42, 2, TimeSpan.Zero),
        DataQuality.Good
    );

    private readonly ServiceProvider _services = new ServiceCollection().AddMetrics().BuildServiceProvider();
    private readonly IMeterFactory _meterFactory;
    private readonly MqttMetrics _metrics;
    private readonly MqttDataTarget _target = MqttDataTarget.Create(
        "Broker",
        MqttDataTargetConfiguration.Create(new Uri("mqtt://broker.local"), [MqttTopicLevel.Literal("plant")])
    );

    public MqttMetricsTests()
    {
        _meterFactory = _services.GetRequiredService<IMeterFactory>();
        _metrics = new MqttMetrics(_meterFactory);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string TargetId => _target.Id.Value.ToString();

    public void Dispose() => _services.Dispose();

    [Fact]
    public async Task PublishAsync_WhenNotConnected_CountsEveryDataPointAsFailed()
    {
        using MetricCollector<long> failed = Collect<long>("androd.mqtt.datapoints.failed");
        await using MqttDataTargetPublisher publisher = CreatePublisher(Substitute.For<IMqttClient>());

        await publisher.PublishAsync([DataPoint, DataPoint], Ct);

        CollectedMeasurement<long> measurement = Assert.Single(failed.GetMeasurementSnapshot());
        Assert.Equal(2, measurement.Value);
        Assert.Equal(TargetId, measurement.Tags[MqttMetrics.TAG_TARGET_ID]);
        Assert.Equal(MqttMetrics.ERROR_NOT_CONNECTED, measurement.Tags[MetricConventions.TAG_ERROR_TYPE]);
    }

    [Fact]
    public async Task PublishAsync_WhenAcknowledged_RecordsPublishedAndLatencies()
    {
        using MetricCollector<long> published = Collect<long>("androd.mqtt.datapoints.published");
        using MetricCollector<double> latency = Collect<double>("androd.mqtt.datapoint.latency");
        using MetricCollector<double> age = Collect<double>("androd.mqtt.datapoint.age");
        using MetricCollector<double> duration = Collect<double>("androd.mqtt.publish.duration");
        await using MqttDataTargetPublisher publisher = CreatePublisher(
            ConnectedClient(MqttClientPublishReasonCode.Success)
        );

        Result result = await publisher.PublishAsync([DataPoint], Ct);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, published.LastMeasurement?.Value);
        Assert.Equal(TargetId, published.LastMeasurement?.Tags[MqttMetrics.TAG_TARGET_ID]);
        Assert.NotNull(duration.LastMeasurement);
        // The data point was sampled one second before it was received.
        double ageSeconds = Assert.Single(age.GetMeasurementSnapshot()).Value;
        double latencySeconds = Assert.Single(latency.GetMeasurementSnapshot()).Value;
        Assert.Equal(1.0, ageSeconds - latencySeconds, precision: 6);
    }

    [Fact]
    public async Task PublishAsync_WhenBrokerRejects_CountsRemainingDataPointsWithReasonCode()
    {
        using MetricCollector<long> failed = Collect<long>("androd.mqtt.datapoints.failed");
        await using MqttDataTargetPublisher publisher = CreatePublisher(
            ConnectedClient(MqttClientPublishReasonCode.NotAuthorized)
        );

        await publisher.PublishAsync([DataPoint, DataPoint, DataPoint], Ct);

        CollectedMeasurement<long> measurement = Assert.Single(failed.GetMeasurementSnapshot());
        Assert.Equal(3, measurement.Value);
        Assert.Equal(
            nameof(MqttClientPublishReasonCode.NotAuthorized),
            measurement.Tags[MetricConventions.TAG_ERROR_TYPE]
        );
    }

    [Fact]
    public async Task Connections_CountsConnectedPublishersUntilDisposed()
    {
        using MetricCollector<int> connections = Collect<int>("androd.mqtt.connections");
        MqttDataTargetPublisher publisher = CreatePublisher(ConnectedClient(MqttClientPublishReasonCode.Success));

        connections.RecordObservableInstruments();
        Assert.Equal(1, connections.LastMeasurement?.Value);
        Assert.Equal(TargetId, connections.LastMeasurement?.Tags[MqttMetrics.TAG_TARGET_ID]);

        await publisher.DisposeAsync();
        connections.Clear();
        connections.RecordObservableInstruments();
        Assert.Empty(connections.GetMeasurementSnapshot());
    }

    private MetricCollector<T> Collect<T>(string instrumentName)
        where T : struct => new(_meterFactory, MqttMetrics.METER_NAME, instrumentName);

    private MqttDataTargetPublisher CreatePublisher(IMqttClient client) =>
        new(_target, client, _metrics, TimeProvider.System, NullLogger<MqttDataTargetPublisher>.Instance);

    private static IMqttClient ConnectedClient(MqttClientPublishReasonCode reasonCode)
    {
        IMqttClient client = Substitute.For<IMqttClient>();
        client.IsConnected.Returns(true);
        client
            .PublishAsync(Arg.Any<MqttApplicationMessage>(), Arg.Any<CancellationToken>())
            .Returns(new MqttClientPublishResult(null, reasonCode, string.Empty, []));

        return client;
    }
}
