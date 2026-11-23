using AndRod.Solutions.Domain.DataPoints;
using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.DataTargets.Mqtt;
using AndRod.Solutions.Domain.DataTargets.RabbitMq;
using AndRod.Solutions.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace AndRod.Solutions.Infrastructure.Tests.Persistence;

public sealed class DataTargetPersistenceTests : IDisposable
{
    private static readonly Uri RabbitMqUrl = new("amqp://broker.local:5672/plant");

    private readonly SqliteDb _db = new();

    public void Dispose() => _db.Dispose();

    private static RabbitMqDataTarget NewRabbitMqTarget(
        string name = "Plant Broker",
        string exchange = "telemetry"
    ) =>
        RabbitMqDataTarget.Create(
            name,
            RabbitMqDataTargetConfiguration.Create(RabbitMqUrl, exchange, "line1.temperature")
        );

    private async Task SaveAsync(params DataTarget[] targets)
    {
        await using AppDbContext db = _db.CreateContext();
        db.DataTargets.AddRange(targets);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static Task<DataTarget> LoadAsync(AppDbContext db, DataTargetId id) =>
        db.DataTargets.SingleAsync(x => x.Id == id, TestContext.Current.CancellationToken);

    [Fact]
    public async Task RabbitMqTarget_Rehydration_PreservesIdsAndState()
    {
        RabbitMqDataTarget original = NewRabbitMqTarget();
        await SaveAsync(original);

        await using AppDbContext db = _db.CreateContext();
        RabbitMqDataTarget loaded = Assert.IsType<RabbitMqDataTarget>(
            await LoadAsync(db, original.Id)
        );

        Assert.NotSame(original, loaded);
        Assert.Equal(original, loaded);
        Assert.Equal("Plant Broker", loaded.Name);

        // Configuration is auto-included, no explicit Include needed.
        Assert.Equal(original.Configuration.Id, loaded.Configuration.Id);
        Assert.Equal(RabbitMqUrl, loaded.Configuration.BrokerUrl);
        Assert.Equal("telemetry", loaded.Configuration.Exchange);
        Assert.Equal("line1.temperature", loaded.Configuration.RoutingKey);
    }

    [Fact]
    public async Task RabbitMqTarget_DefaultExchange_RoundTripsAsEmptyString()
    {
        RabbitMqDataTarget original = NewRabbitMqTarget(
            exchange: RabbitMqDataTargetConfiguration.DefaultExchange
        );
        await SaveAsync(original);

        await using AppDbContext db = _db.CreateContext();
        RabbitMqDataTarget loaded = (RabbitMqDataTarget)await LoadAsync(db, original.Id);

        Assert.Equal(string.Empty, loaded.Configuration.Exchange);
    }

    [Fact]
    public async Task MqttAndRabbitMqTargets_AreRehydratedAsTheirOwnTypes()
    {
        MqttDataTarget mqtt = MqttDataTarget.Create(
            "Mqtt Broker",
            MqttDataTargetConfiguration.Create(
                new Uri("mqtt://broker.local:1883"),
                [MqttTopicLevel.Literal("plant"), MqttTopicLevel.SourceId, MqttTopicLevel.Path]
            )
        );
        RabbitMqDataTarget rabbitMq = NewRabbitMqTarget();
        await SaveAsync(mqtt, rabbitMq);

        await using AppDbContext db = _db.CreateContext();

        MqttDataTarget loadedMqtt = Assert.IsType<MqttDataTarget>(await LoadAsync(db, mqtt.Id));
        Assert.Equal(new Uri("mqtt://broker.local:1883"), loadedMqtt.Configuration.BrokerUrl);
        Assert.Equal(
            [MqttTopicLevel.Literal("plant"), MqttTopicLevel.SourceId, MqttTopicLevel.Path],
            loadedMqtt.Configuration.TopicLevels
        );

        RabbitMqDataTarget loadedRabbitMq = Assert.IsType<RabbitMqDataTarget>(
            await LoadAsync(db, rabbitMq.Id)
        );
        Assert.Equal(RabbitMqUrl, loadedRabbitMq.Configuration.BrokerUrl);
    }

    [Fact]
    public async Task MqttTarget_MinimumQualityAndRejectedTopic_RoundTrip()
    {
        MqttDataTarget original = MqttDataTarget.Create(
            "Quality Broker",
            MqttDataTargetConfiguration.Create(
                new Uri("mqtt://broker.local"),
                [MqttTopicLevel.Literal("plant"), MqttTopicLevel.VariableName],
                DataQuality.Uncertain,
                [MqttTopicLevel.Literal("plant"), MqttTopicLevel.Literal("rejected"), MqttTopicLevel.VariableName]
            )
        );
        MqttDataTarget dropping = MqttDataTarget.Create(
            "Dropping Broker",
            MqttDataTargetConfiguration.Create(new Uri("mqtt://broker.local"), [MqttTopicLevel.Literal("plant")])
        );
        await SaveAsync(original, dropping);

        await using AppDbContext db = _db.CreateContext();
        MqttDataTarget loaded = (MqttDataTarget)await LoadAsync(db, original.Id);
        MqttDataTarget loadedDropping = (MqttDataTarget)await LoadAsync(db, dropping.Id);

        Assert.Equal(DataQuality.Uncertain, loaded.Configuration.MinimumQuality);
        Assert.Equal(original.Configuration.RejectedTopicLevels, loaded.Configuration.RejectedTopicLevels);
        Assert.Equal(DataQuality.Good, loadedDropping.Configuration.MinimumQuality);
        Assert.Empty(loadedDropping.Configuration.RejectedTopicLevels);
    }

    [Fact]
    public async Task MqttTopicLevels_AreStoredAsJsonWithKindNames()
    {
        await SaveAsync(
            MqttDataTarget.Create(
                "Mqtt Broker",
                MqttDataTargetConfiguration.Create(
                    new Uri("mqtt://broker.local"),
                    [MqttTopicLevel.Literal("plant"), MqttTopicLevel.VariableId]
                )
            )
        );

        await using AppDbContext db = _db.CreateContext();
        string table = db.Model.FindEntityType(typeof(DataTargetConfiguration))!.GetTableName()!;
        string json = await db
            .Database.SqlQueryRaw<string>($"SELECT \"TopicLevels\" AS \"Value\" FROM \"{table}\"")
            .SingleAsync(TestContext.Current.CancellationToken);

        Assert.Equal("""[{"Kind":"Text","Text":"plant"},{"Kind":"VariableId","Text":null}]""", json);
    }

    [Fact]
    public async Task BrokerUrl_SharesOneColumnAcrossConfigurationTypes()
    {
        await using AppDbContext db = _db.CreateContext();

        IEntityType mqtt = db.Model.FindEntityType(typeof(MqttDataTargetConfiguration))!;
        IEntityType rabbitMq = db.Model.FindEntityType(typeof(RabbitMqDataTargetConfiguration))!;

        // Asked for the table's column: without a table, GetColumnName returns the default, not the uniquified name.
        StoreObjectIdentifier table = StoreObjectIdentifier.Table(mqtt.GetTableName()!);
        Assert.Equal("BrokerUrl", mqtt.FindProperty("BrokerUrl")!.GetColumnName(table));
        Assert.Equal("BrokerUrl", rabbitMq.FindProperty("BrokerUrl")!.GetColumnName(table));
    }

    [Fact]
    public async Task DuplicateName_IsRejectedByDatabase()
    {
        await SaveAsync(NewRabbitMqTarget("Plant Broker"));

        await Assert.ThrowsAsync<DbUpdateException>(() =>
            SaveAsync(NewRabbitMqTarget("Plant Broker"))
        );
    }

    [Fact]
    public async Task DeletingAggregate_CascadesToConfiguration()
    {
        RabbitMqDataTarget original = NewRabbitMqTarget();
        await SaveAsync(original);

        await using (AppDbContext db = _db.CreateContext())
        {
            db.Remove(await LoadAsync(db, original.Id));
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using AppDbContext verify = _db.CreateContext();
        Assert.Equal(
            0,
            await verify
                .Set<DataTargetConfiguration>()
                .CountAsync(TestContext.Current.CancellationToken)
        );
    }

    [Fact]
    public async Task Ids_AreStoredAsPrimitiveGuids()
    {
        await using AppDbContext db = _db.CreateContext();

        foreach (Type type in new[] { typeof(DataTarget), typeof(DataTargetConfiguration) })
        {
            IProperty key = db.Model.FindEntityType(type)!.FindPrimaryKey()!.Properties.Single();
            Assert.Equal(typeof(Guid), key.GetTypeMapping().Converter!.ProviderClrType);
        }
    }
}
