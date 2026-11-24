using System.Diagnostics.Metrics;
using System.Net;
using System.Text.Json;
using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Domain.DataPoints;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataTargets.Mqtt;
using Ardalis.Result;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using MQTTnet;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace AndRod.Solutions.Infrastructure.Mqtt.Tests;

public class MqttDataTargetPublisherTests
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

    [Theory]
    [InlineData("mqtt://broker.local", 1883, false)]
    [InlineData("mqtts://broker.local", 8883, true)]
    [InlineData("mqtt://broker.local:1884", 1884, false)]
    [InlineData("mqtts://broker.local:9000", 9000, true)]
    public void BuildClientOptions_MapsBrokerUrlToHostPortAndTls(string brokerUrl, int expectedPort, bool expectedTls)
    {
        MqttClientOptions options = MqttDataTargetPublisher.BuildClientOptions(Target(brokerUrl), "client-1");

        var tcp = Assert.IsType<MqttClientTcpOptions>(options.ChannelOptions);
        var endpoint = Assert.IsType<DnsEndPoint>(tcp.RemoteEndpoint);
        Assert.Equal("broker.local", endpoint.Host);
        Assert.Equal(expectedPort, endpoint.Port);
        Assert.Equal(expectedTls, tcp.TlsOptions.UseTls);
    }

    [Fact]
    public void BuildClientOptions_UsesTheGivenClientId()
    {
        Assert.Equal(
            "client-1",
            MqttDataTargetPublisher.BuildClientOptions(Target("mqtt://broker.local"), "client-1").ClientId
        );
    }

    [Fact]
    public void NewClientId_IsUniquePerPublisherButNamesTheTarget()
    {
        MqttDataTarget target = Target("mqtt://broker.local");

        string first = MqttDataTargetPublisher.NewClientId(target.Id);
        string second = MqttDataTargetPublisher.NewClientId(target.Id);

        Assert.NotEqual(first, second);
        Assert.StartsWith($"androd-{target.Id}-", first);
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

    [Theory]
    [InlineData(double.NaN, "NaN")]
    [InlineData(double.PositiveInfinity, "Infinity")]
    public void BuildMessage_SerializesNonFiniteValuesAsStrings(double value, string expected)
    {
        MqttApplicationMessage message = MqttDataTargetPublisher.BuildMessage(
            "plant/line1",
            DataPoint with
            {
                Value = value,
            }
        );

        using JsonDocument payload = JsonDocument.Parse(message.ConvertPayloadToString());
        Assert.Equal(expected, payload.RootElement.GetProperty("value").GetString());
    }

    [Fact]
    public void RenderTopic_FillsPerValueLevelsAndEscapesThePath()
    {
        string topic = MqttDataTargetPublisher.RenderTopic(
            [MqttTopicLevel.Literal("plant"), MqttTopicLevel.SourceId, MqttTopicLevel.VariableId, MqttTopicLevel.Path],
            DataPoint with
            {
                Path = "Line1/Temp",
            }
        );

        Assert.Equal($"plant/{DataPoint.SourceId.Value}/{DataPoint.VariableId.Value}/Line1%2FTemp", topic);
    }

    [Fact]
    public void RenderTopic_FillsNamesAndEscapesThem()
    {
        string topic = MqttDataTargetPublisher.RenderTopic(
            [MqttTopicLevel.Literal("plant"), MqttTopicLevel.SourceName, MqttTopicLevel.VariableName],
            DataPoint
        );

        Assert.Equal("plant/Press-01/Machine1%2FTemperature", topic);
    }

    [Fact]
    public async Task PublishAsync_WhenNotConnected_ReturnsUnavailable()
    {
        await using ServiceProvider services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        IMeterFactory meterFactory = services.GetRequiredService<IMeterFactory>();
        await using var publisher = new MqttDataTargetPublisher(
            Target("mqtt://broker.local"),
            new MqttClientFactory().CreateMqttClient(),
            new MqttMetrics(meterFactory),
            TimeProvider.System,
            NullLogger<MqttDataTargetPublisher>.Instance
        );

        Result result = await publisher.PublishAsync([DataPoint], TestContext.Current.CancellationToken);

        Assert.Equal(ResultStatus.Unavailable, result.Status);
    }

    [Fact]
    public async Task CheckHealthAsync_WhenNotConnected_IsUnhealthy()
    {
        IMqttClient client = Substitute.For<IMqttClient>();
        await using ServiceProvider services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        await using MqttDataTargetPublisher publisher = CreatePublisher(client, services);

        HealthCheckResult result = await publisher.CheckHealthAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        await client.DidNotReceiveWithAnyArgs().PingAsync(default);
    }

    [Fact]
    public async Task CheckHealthAsync_WhenTheBrokerAnswersThePing_IsHealthy()
    {
        IMqttClient client = Substitute.For<IMqttClient>();
        client.IsConnected.Returns(true);
        await using ServiceProvider services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        await using MqttDataTargetPublisher publisher = CreatePublisher(client, services);

        HealthCheckResult result = await publisher.CheckHealthAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HealthStatus.Healthy, result.Status);
        await client.ReceivedWithAnyArgs(1).PingAsync(default);
    }

    [Fact]
    public async Task CheckHealthAsync_WhenThePingFails_IsUnhealthy()
    {
        IMqttClient client = Substitute.For<IMqttClient>();
        client.IsConnected.Returns(true);
        client.PingAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("connection reset"));
        await using ServiceProvider services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        await using MqttDataTargetPublisher publisher = CreatePublisher(client, services);

        HealthCheckResult result = await publisher.CheckHealthAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.Contains("connection reset", result.Description);
    }

    [Fact]
    public async Task PublishAsync_WithoutRejectedTopic_DropsRejectedValuesAndPublishesTheRest()
    {
        IMqttClient client = ConnectedClient();
        await using ServiceProvider services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        await using MqttDataTargetPublisher publisher = CreatePublisher(client, services);

        Result result = await publisher.PublishAsync(
            [DataPoint, DataPoint with { Quality = DataQuality.Bad }, DataPoint with { Value = 80.0 }],
            TestContext.Current.CancellationToken
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(["plant/line1", "plant/line1"], PublishedTopics(client));
    }

    [Fact]
    public async Task PublishAsync_WithRejectedTopic_PublishesRejectedValuesThere()
    {
        IMqttClient client = ConnectedClient();
        await using ServiceProvider services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        await using MqttDataTargetPublisher publisher = CreatePublisher(
            client,
            services,
            DataQuality.Good,
            [MqttTopicLevel.Literal("plant"), MqttTopicLevel.Literal("rejected"), MqttTopicLevel.VariableName]
        );

        Result result = await publisher.PublishAsync(
            [DataPoint, DataPoint with { Quality = DataQuality.Uncertain }],
            TestContext.Current.CancellationToken
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(["plant/line1", "plant/rejected/Machine1%2FTemperature"], PublishedTopics(client));
    }

    [Fact]
    public async Task PublishAsync_WithMinimumQualityUncertain_PublishesUncertainValuesToTheTopic()
    {
        IMqttClient client = ConnectedClient();
        await using ServiceProvider services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        await using MqttDataTargetPublisher publisher = CreatePublisher(client, services, DataQuality.Uncertain);

        Result result = await publisher.PublishAsync(
            [DataPoint with { Quality = DataQuality.Uncertain }, DataPoint with { Quality = DataQuality.Bad }],
            TestContext.Current.CancellationToken
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(["plant/line1"], PublishedTopics(client));
    }

    private static IMqttClient ConnectedClient()
    {
        IMqttClient client = Substitute.For<IMqttClient>();
        client.IsConnected.Returns(true);
        client
            .PublishAsync(Arg.Any<MqttApplicationMessage>(), Arg.Any<CancellationToken>())
            .Returns(new MqttClientPublishResult(null, MqttClientPublishReasonCode.Success, null, []));
        return client;
    }

    private static string[] PublishedTopics(IMqttClient client) =>
        [
            .. client
                .ReceivedCalls()
                .Where(c => c.GetMethodInfo().Name == nameof(IMqttClient.PublishAsync))
                .Select(c => ((MqttApplicationMessage)c.GetArguments()[0]!).Topic),
        ];

    private static MqttDataTargetPublisher CreatePublisher(
        IMqttClient client,
        IServiceProvider services,
        DataQuality minimumQuality = DataQuality.Good,
        IEnumerable<MqttTopicLevel>? rejectedTopicLevels = null
    ) =>
        new(
            Target("mqtt://broker.local", minimumQuality, rejectedTopicLevels),
            client,
            new MqttMetrics(services.GetRequiredService<IMeterFactory>()),
            TimeProvider.System,
            NullLogger<MqttDataTargetPublisher>.Instance
        );

    private static MqttDataTarget Target(
        string brokerUrl,
        DataQuality minimumQuality = DataQuality.Good,
        IEnumerable<MqttTopicLevel>? rejectedTopicLevels = null
    ) =>
        MqttDataTarget.Create(
            "Broker",
            MqttDataTargetConfiguration.Create(
                new Uri(brokerUrl),
                [MqttTopicLevel.Literal("plant"), MqttTopicLevel.Literal("line1")],
                minimumQuality,
                rejectedTopicLevels
            )
        );
}

public class MqttTopicEscapingTests
{
    [Theory]
    [InlineData("ns=2;s=Machine1.Temperature", "ns=2;s=Machine1.Temperature")]
    [InlineData("Line1_Temp", "Line1_Temp")]
    [InlineData("Line1/Temp", "Line1%2FTemp")]
    [InlineData("a+b#c", "a%2Bb%23c")]
    [InlineData("a\0b", "a%00b")]
    [InlineData("100%", "100%25")]
    [InlineData("a%2Fb", "a%252Fb")]
    public void EscapeTopicLevel_PercentEncodesReservedCharacters(string value, string expected)
    {
        Assert.Equal(expected, MqttDataTargetPublisher.EscapeTopicLevel(value));
    }

    [Theory]
    [InlineData("Line1/Motor", "Line1_Motor")]
    [InlineData("Tank#1", "Tank_1")]
    [InlineData("a/b", "a%2Fb")]
    public void EscapeTopicLevel_DifferentValues_StayDifferent(string first, string second)
    {
        Assert.NotEqual(
            MqttDataTargetPublisher.EscapeTopicLevel(first),
            MqttDataTargetPublisher.EscapeTopicLevel(second)
        );
    }

    [Theory]
    [InlineData("ns=2;s=Line1/Motor")]
    [InlineData("a%2Fb/c+d#e\0f%")]
    public void EscapeTopicLevel_IsReversedByUnescapeDataString(string value)
    {
        string escaped = MqttDataTargetPublisher.EscapeTopicLevel(value);

        Assert.DoesNotContain('/', escaped);
        Assert.Equal(value, Uri.UnescapeDataString(escaped));
    }
}
