using AndRod.Solutions.Application.DataTargets.DeleteDataTarget;
using AndRod.Solutions.Application.DataTargets.GetDataTargets;
using AndRod.Solutions.Application.DataTargets.Mqtt.CreateMqttDataTarget;
using AndRod.Solutions.Application.DataTargets.Mqtt.GetMqttDataTarget;
using AndRod.Solutions.Application.DataTargets.Mqtt.UpdateMqttDataTarget;
using AndRod.Solutions.Application.DataTargets.RabbitMq.CreateRabbitMqDataTarget;
using AndRod.Solutions.Application.DataTargets.RabbitMq.GetRabbitMqDataTarget;
using AndRod.Solutions.Application.DataTargets.RabbitMq.UpdateRabbitMqDataTarget;
using AndRod.Solutions.Base.Domain.ValueObjects;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.DataTargets.Mqtt;
using AndRod.Solutions.Domain.Routes;
using AndRod.Solutions.Infrastructure.Persistence;
using Ardalis.Result;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Infrastructure.Tests.Setup;

public sealed class DataTargetSetupTests : IAsyncDisposable
{
    private readonly MediatorTestHost _host = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    private Task<Result<DataTargetId>> CreateMqttAsync(string name = "Broker", string url = "mqtt://broker:1883") =>
        _host.SendAsync(
            new CreateMqttDataTargetCommand(name, url, [MqttTopicLevel.Literal("plant"), MqttTopicLevel.VariableId])
        );

    [Fact]
    public async Task CreateMqtt_StoresBrokerAndTopic()
    {
        Result<DataTargetId> created = await CreateMqttAsync();

        Assert.True(created.IsSuccess, string.Join("; ", created.Errors));
        MqttDataTargetDetails details = (await _host.QueryAsync(new GetMqttDataTargetQuery(created.Value))).Value;
        Assert.Equal("mqtt://broker:1883/", details.BrokerUrl);
        Assert.Equal([MqttTopicLevel.Literal("plant"), MqttTopicLevel.VariableId], details.TopicLevels);
    }

    [Fact]
    public async Task CreateMqtt_AmqpUrl_IsInvalid()
    {
        Result<DataTargetId> created = await CreateMqttAsync(url: "amqp://broker");

        Assert.Equal(ResultStatus.Invalid, created.Status);
    }

    [Fact]
    public async Task CreateMqtt_NoTopicLevels_IsInvalid()
    {
        Result<DataTargetId> created = await _host.SendAsync(
            new CreateMqttDataTargetCommand("Broker", "mqtt://broker", [])
        );

        Assert.Equal(ResultStatus.Invalid, created.Status);
    }

    [Fact]
    public async Task CreateMqtt_NameOfRabbitMqTarget_IsConflict()
    {
        await _host.SendAsync(new CreateRabbitMqDataTargetCommand("Broker", "amqp://broker", "", "values"));

        Result<DataTargetId> created = await CreateMqttAsync();

        Assert.Equal(ResultStatus.Conflict, created.Status);
    }

    [Fact]
    public async Task UpdateMqtt_ReplacesTopicLevels()
    {
        DataTargetId id = (await CreateMqttAsync()).Value;
        MqttDataTargetDetails details = (await _host.QueryAsync(new GetMqttDataTargetQuery(id))).Value;

        Result updated = await _host.SendAsync(
            new UpdateMqttDataTargetCommand(
                id,
                details.Version,
                "Broker 2",
                "mqtts://broker:8883",
                [MqttTopicLevel.SourceId, MqttTopicLevel.Path, MqttTopicLevel.Literal("value")]
            )
        );

        Assert.True(updated.IsSuccess, string.Join("; ", updated.Errors));
        await using AppDbContext db = _host.Db.CreateContext();
        MqttDataTarget stored = await db.DataTargets.OfType<MqttDataTarget>().SingleAsync(Ct);
        Assert.Equal("Broker 2", stored.Name);
        Assert.Equal(new Uri("mqtts://broker:8883"), stored.Configuration.BrokerUrl);
        Assert.Equal("{sourceId}/{path}/value", stored.Configuration.TopicDisplay);
    }

    [Fact]
    public async Task UpdateMqtt_StaleVersion_IsConflict()
    {
        DataTargetId id = (await CreateMqttAsync()).Value;
        long staleVersion = (await _host.QueryAsync(new GetMqttDataTargetQuery(id))).Value.Version;
        await _host.SendAsync(
            new UpdateMqttDataTargetCommand(id, staleVersion, "Broker 2", "mqtt://broker", [MqttTopicLevel.Path])
        );

        Result updated = await _host.SendAsync(
            new UpdateMqttDataTargetCommand(id, staleVersion, "Broker 3", "mqtt://broker", [MqttTopicLevel.Path])
        );

        Assert.Equal(ResultStatus.Conflict, updated.Status);
    }

    [Fact]
    public async Task RabbitMq_CreateAndUpdate()
    {
        Result<DataTargetId> created = await _host.SendAsync(
            new CreateRabbitMqDataTargetCommand("Rabbit", "amqp://broker:5672/plant", null, "line1.{variableId}")
        );
        Assert.True(created.IsSuccess, string.Join("; ", created.Errors));
        RabbitMqDataTargetDetails details = (
            await _host.QueryAsync(new GetRabbitMqDataTargetQuery(created.Value))
        ).Value;
        Assert.Equal("", details.Exchange);

        Result updated = await _host.SendAsync(
            new UpdateRabbitMqDataTargetCommand(
                created.Value,
                details.Version,
                "Rabbit",
                "amqps://broker",
                "values",
                "{path}"
            )
        );

        Assert.True(updated.IsSuccess, string.Join("; ", updated.Errors));
        details = (await _host.QueryAsync(new GetRabbitMqDataTargetQuery(created.Value))).Value;
        Assert.Equal("amqps://broker/", details.BrokerUrl);
        Assert.Equal("values", details.Exchange);
        Assert.Equal("{path}", details.RoutingKey);
    }

    [Fact]
    public async Task RabbitMq_UnknownPlaceholder_IsInvalid()
    {
        Result<DataTargetId> created = await _host.SendAsync(
            new CreateRabbitMqDataTargetCommand("Rabbit", "amqp://broker", null, "line1.{unknown}")
        );

        Assert.Equal(ResultStatus.Invalid, created.Status);
    }

    [Fact]
    public async Task Delete_UsedByRoute_IsConflict_OtherwiseDeletes()
    {
        DataTargetId used = (await CreateMqttAsync("Used")).Value;
        DataTargetId unused = (await CreateMqttAsync("Unused")).Value;
        OpcUaDataSource source = OpcUaDataSource.Create(
            "Line 1",
            OpcUaDataSourceConfiguration.Create(new Uri("opc.tcp://plc:4840"), "None", "anonymous", Secret.Empty)
        );
        _host.Seed(source, Route.Create("Line 1 to broker", [source.Id], [used]));

        Assert.Equal(ResultStatus.Conflict, (await _host.SendAsync(new DeleteDataTargetCommand(used))).Status);
        Assert.True((await _host.SendAsync(new DeleteDataTargetCommand(unused))).IsSuccess);

        IReadOnlyList<DataTargetSummary> targets = await _host.QueryAsync(new GetDataTargetsQuery());
        DataTargetSummary remaining = Assert.Single(targets);
        Assert.Equal(used, remaining.Id);
        Assert.Equal(["Line 1 to broker"], remaining.RouteNames);
    }
}
