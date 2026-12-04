using AndRod.Solutions.Base.Domain.ValueObjects;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.DataTargets.Mqtt;
using AndRod.Solutions.Domain.DataTargets.RabbitMq;
using AndRod.Solutions.Domain.Routes;
using AndRod.Solutions.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Infrastructure.Tests.Persistence;

public sealed class RoutePersistenceTests : IDisposable
{
    private readonly SqliteDb _db = new();
    private readonly DataSourceId _sourceId;
    private readonly DataSourceId _secondSourceId;
    private readonly DataTargetId _mqttId;
    private readonly DataTargetId _rabbitMqId;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public RoutePersistenceTests()
    {
        OpcUaDataSource source = OpcUaDataSource.Create(
            "Line 1",
            OpcUaDataSourceConfiguration.Create(
                new Uri("opc.tcp://plc-01.local:4840"),
                "Basic256Sha256",
                "operator",
                Secret.Create("s3cret").Value
            )
        );
        OpcUaDataSource second = OpcUaDataSource.Create(
            "Line 2",
            OpcUaDataSourceConfiguration.Create(new Uri("opc.tcp://plc-02.local:4840"), "None", "anonymous", Secret.Empty)
        );
        MqttDataTarget mqtt = MqttDataTarget.Create(
            "Mqtt Broker",
            MqttDataTargetConfiguration.Create(
                new Uri("mqtt://broker.local:1883"),
                [MqttTopicLevel.Literal("plant"), MqttTopicLevel.Literal("line1")]
            )
        );
        RabbitMqDataTarget rabbitMq = RabbitMqDataTarget.Create(
            "Plant Broker",
            RabbitMqDataTargetConfiguration.Create(new Uri("amqp://broker.local:5672/plant"), "telemetry", "line1")
        );

        _sourceId = source.Id;
        _secondSourceId = second.Id;
        _mqttId = mqtt.Id;
        _rabbitMqId = rabbitMq.Id;

        using AppDbContext db = _db.CreateContext();
        db.AddRange(source, second, mqtt, rabbitMq);
        db.SaveChanges();
    }

    public void Dispose() => _db.Dispose();

    private Route NewRoute(string name = "Line 1 to brokers") => Route.Create(name, [_sourceId, _secondSourceId], [_mqttId, _rabbitMqId]);

    private async Task SaveAsync(Route route)
    {
        await using AppDbContext db = _db.CreateContext();
        db.Routes.Add(route);
        await db.SaveChangesAsync(Ct);
    }

    private static Task<Route> LoadAsync(AppDbContext db, RouteId id) => db.Routes.SingleAsync(x => x.Id == id, Ct);

    [Fact]
    public async Task Rehydration_PreservesIdsSourcesAndTargets()
    {
        Route original = NewRoute();
        await SaveAsync(original);

        await using AppDbContext db = _db.CreateContext();
        Route loaded = await LoadAsync(db, original.Id);

        Assert.NotSame(original, loaded);
        Assert.Equal(original, loaded);
        Assert.Equal("Line 1 to brokers", loaded.Name);

        // Sources and targets are auto-included, no explicit Include needed.
        Assert.Equal(2, loaded.Sources.Count);
        Assert.Equal(
            original.Sources.Select(x => (x.Id, x.SourceId)).Order(),
            loaded.Sources.Select(x => (x.Id, x.SourceId)).Order()
        );
        Assert.Equal(
            original.Targets.Select(t => (t.Id, t.TargetId)).Order(),
            loaded.Targets.Select(t => (t.Id, t.TargetId)).Order()
        );
    }

    [Fact]
    public async Task UnknownSource_IsRejectedByDatabase()
    {
        Route route = Route.Create("Orphan", [DataSourceId.New()], [_mqttId]);

        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(route));
    }

    [Fact]
    public async Task UnknownTarget_IsRejectedByDatabase()
    {
        Route route = Route.Create("Orphan", [_sourceId], [DataTargetId.New()]);

        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(route));
    }

    [Fact]
    public async Task DuplicateSourceInRoute_IsRejectedByDatabase()
    {
        Route original = NewRoute();
        await SaveAsync(original);

        await using AppDbContext db = _db.CreateContext();
        Exception ex = await Record.ExceptionAsync(() =>
            db.Database.ExecuteSqlRawAsync(
                "INSERT INTO RouteSources (Id, RouteId, SourceId) VALUES ({0}, {1}, {2})",
                [Guid.CreateVersion7(), original.Id.Value, _sourceId.Value],
                Ct
            )
        );

        Assert.True(ex is DbUpdateException or SqliteException, ex?.ToString() ?? "no exception");
    }

    [Fact]
    public async Task DuplicateName_IsRejectedByDatabase()
    {
        await SaveAsync(NewRoute("Line 1"));

        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(NewRoute("Line 1")));
    }

    [Fact]
    public async Task DeletingRoutedSource_IsRejectedByDatabase()
    {
        await SaveAsync(NewRoute());

        await using AppDbContext db = _db.CreateContext();
        db.Remove(await db.DataSources.SingleAsync(x => x.Id == _sourceId, Ct));

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
    }

    [Fact]
    public async Task DeletingSourceUsedAsSecondSource_IsRejectedByDatabase()
    {
        await SaveAsync(NewRoute());

        await using AppDbContext db = _db.CreateContext();
        db.Remove(await db.DataSources.SingleAsync(x => x.Id == _secondSourceId, Ct));

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
    }

    [Fact]
    public async Task DeletingRoutedTarget_IsRejectedByDatabase()
    {
        await SaveAsync(NewRoute());

        await using AppDbContext db = _db.CreateContext();
        db.Remove(await db.DataTargets.SingleAsync(x => x.Id == _mqttId, Ct));

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
    }

    [Fact]
    public async Task DeletingRoute_CascadesToSourcesAndTargetsButKeepsDataSourcesAndDataTargets()
    {
        Route original = NewRoute();
        await SaveAsync(original);

        await using (AppDbContext db = _db.CreateContext())
        {
            db.Remove(await LoadAsync(db, original.Id));
            await db.SaveChangesAsync(Ct);
        }

        await using AppDbContext verify = _db.CreateContext();
        Assert.Equal(0, await verify.Set<RouteSource>().CountAsync(Ct));
        Assert.Equal(0, await verify.Set<RouteTarget>().CountAsync(Ct));
        Assert.Equal(2, await verify.DataSources.CountAsync(Ct));
        Assert.Equal(2, await verify.DataTargets.CountAsync(Ct));
    }

    [Fact]
    public async Task RemovingTarget_BumpsRouteVersionOnly()
    {
        Route original = NewRoute();
        await SaveAsync(original);

        await using (AppDbContext db = _db.CreateContext())
        {
            Route route = await LoadAsync(db, original.Id);
            route.RemoveTarget(_mqttId);
            await db.SaveChangesAsync(Ct);
        }

        await using AppDbContext verify = _db.CreateContext();
        Route loaded = await LoadAsync(verify, original.Id);
        Assert.Equal(1, loaded.Version);
        Assert.Equal([_rabbitMqId], loaded.Targets.Select(t => t.TargetId));
        Assert.Equal(0, (await verify.DataSources.SingleAsync(x => x.Id == _sourceId, Ct)).Version);
        Assert.Equal(0, (await verify.DataTargets.SingleAsync(x => x.Id == _mqttId, Ct)).Version);
    }

    [Fact]
    public async Task RemovingSource_BumpsRouteVersionOnly()
    {
        Route original = NewRoute();
        await SaveAsync(original);

        await using (AppDbContext db = _db.CreateContext())
        {
            Route route = await LoadAsync(db, original.Id);
            route.RemoveSource(_sourceId);
            await db.SaveChangesAsync(Ct);
        }

        await using AppDbContext verify = _db.CreateContext();
        Route loaded = await LoadAsync(verify, original.Id);
        Assert.Equal(1, loaded.Version);
        Assert.Equal([_secondSourceId], loaded.Sources.Select(x => x.SourceId));
        Assert.Equal(0, (await verify.DataSources.SingleAsync(x => x.Id == _sourceId, Ct)).Version);
        Assert.Equal(0, (await verify.DataSources.SingleAsync(x => x.Id == _secondSourceId, Ct)).Version);
    }
}
