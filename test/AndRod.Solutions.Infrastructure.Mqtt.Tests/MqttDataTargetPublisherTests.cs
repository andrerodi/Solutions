using System.Net;
using System.Text.Json;
using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataTargets.Mqtt;
using Ardalis.Result;
using Microsoft.Extensions.Logging.Abstractions;
using MQTTnet;

namespace AndRod.Solutions.Infrastructure.Mqtt.Tests;

public class MqttDataTargetPublisherTests
{
    private static readonly DataPoint DataPoint = new(
        DataSourceId.New(),
        DataSourceVariableId.New(),
        "ns=2;s=Machine1.Temperature",
        73.4,
        new DateTimeOffset(2026, 11, 18, 10, 42, 1, TimeSpan.Zero),
        new DateTimeOffset(2026, 11, 18, 10, 42, 2, TimeSpan.Zero),
        DataQuality.Good
    );

    [Theory]
    [InlineData("mqtt://broker.local", 1883, false)]
    [InlineData("mqtts://broker.local", 8883, true)]
    [InlineData("mqtt://broker.local:1884", 1884, false)]
    [InlineData("mqtts://broker.local:9000", 9000, true)]
    public void BuildClientOptions_MapsBrokerUrlToHostPortAndTls(string brokerUrl, int expectedPort, bool expectedTls)
    {
        MqttClientOptions options = MqttDataTargetPublisher.BuildClientOptions(Target(brokerUrl));

        var tcp = Assert.IsType<MqttClientTcpOptions>(options.ChannelOptions);
        var endpoint = Assert.IsType<DnsEndPoint>(tcp.RemoteEndpoint);
        Assert.Equal("broker.local", endpoint.Host);
        Assert.Equal(expectedPort, endpoint.Port);
        Assert.Equal(expectedTls, tcp.TlsOptions.UseTls);
    }

    [Fact]
    public void BuildMessage_SerializesDataPointAsJsonToConfiguredTopic()
    {
        MqttApplicationMessage message = MqttDataTargetPublisher.BuildMessage("plant/line1", DataPoint);

        Assert.Equal("plant/line1", message.Topic);
        using JsonDocument payload = JsonDocument.Parse(message.ConvertPayloadToString());
        JsonElement root = payload.RootElement;
        Assert.Equal(DataPoint.SourceId.Value, root.GetProperty("sourceId").GetGuid());
        Assert.Equal("ns=2;s=Machine1.Temperature", root.GetProperty("path").GetString());
        Assert.Equal(73.4, root.GetProperty("value").GetDouble());
        Assert.Equal("Good", root.GetProperty("quality").GetString());
    }

    [Fact]
    public async Task PublishAsync_WhenNotConnected_ReturnsUnavailable()
    {
        await using var publisher = new MqttDataTargetPublisher(
            Target("mqtt://broker.local"),
            new MqttClientFactory().CreateMqttClient(),
            NullLogger<MqttDataTargetPublisher>.Instance
        );

        Result result = await publisher.PublishAsync([DataPoint], TestContext.Current.CancellationToken);

        Assert.Equal(ResultStatus.Unavailable, result.Status);
    }

    private static MqttDataTarget Target(string brokerUrl) =>
        MqttDataTarget.Create("Broker", MqttDataTargetConfiguration.Create(new Uri(brokerUrl), "plant/line1"));
}
