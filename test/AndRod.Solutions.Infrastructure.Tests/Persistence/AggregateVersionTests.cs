using AndRod.Solutions.Base.Domain.Entities;
using AndRod.Solutions.Base.Domain.ValueObjects;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Infrastructure.Persistence;
using AndRod.Solutions.Infrastructure.Persistence.Concurrency;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Infrastructure.Tests.Persistence;

public sealed class AggregateVersionTests : IDisposable
{
    private const string PATH_1 = "opc.ua://plc-01.local:4840/ns2/Line1/Temperature";
    private const string PATH_2 = "opc.ua://plc-01.local:4840/ns2/Line1/Pressure";
    private const string PATH_3 = "opc.ua://plc-01.local:4840/ns2/Line1/Flow";

    private readonly SqliteDb _db = new();
    private readonly DataSourceId _id;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public AggregateVersionTests()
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
        source.AddVariableEndpoint(OpcUaDataSourceVariable.Create(PATH_1));
        _id = source.Id;

        using AppDbContext db = _db.CreateContext();
        db.Add(source);
        db.SaveChanges();
    }

    public void Dispose() => _db.Dispose();

    private static OpcUaDataSource Load(AppDbContext db, DataSourceId id) =>
        (OpcUaDataSource)db.EndpointSources.Single(x => x.Id == id);

    private long StoredVersion()
    {
        using AppDbContext db = _db.CreateContext();
        return Load(db, _id).Version;
    }

    private async Task<long> ChangeAndSaveAsync(Action<AppDbContext, OpcUaDataSource> change)
    {
        await using AppDbContext db = _db.CreateContext();
        OpcUaDataSource source = Load(db, _id);
        change(db, source);
        await db.SaveChangesAsync(Ct);
        return source.Version;
    }

    [Fact]
    public void Version_IsConcurrencyTokenOfAggregateRoot()
    {
        using AppDbContext db = _db.CreateContext();

        Assert.True(
            db.Model.FindEntityType(typeof(DataSource))!
                .FindProperty(nameof(IAggregateRoot.Version))!
                .IsConcurrencyToken
        );
    }

    [Fact]
    public void NewAggregate_IsStoredWithVersion0()
    {
        Assert.Equal(0, StoredVersion());
    }

    [Fact]
    public async Task SaveWithoutChanges_KeepsVersion()
    {
        Assert.Equal(0, await ChangeAndSaveAsync((_, _) => { }));
        Assert.Equal(0, StoredVersion());
    }

    [Fact]
    public async Task ChangingRootProperty_IncrementsVersion()
    {
        long version = await ChangeAndSaveAsync(
            (db, s) => db.Entry<DataSource>(s).Property(x => x.Name).CurrentValue = "Line 2"
        );

        Assert.Equal(1, version);
        Assert.Equal(1, StoredVersion());
    }

    [Fact]
    public async Task AddingChild_IncrementsVersion()
    {
        await ChangeAndSaveAsync(
            (_, s) => s.AddVariableEndpoint(OpcUaDataSourceVariable.Create(PATH_2))
        );

        Assert.Equal(1, StoredVersion());
    }

    [Fact]
    public async Task ModifyingChild_IncrementsVersion()
    {
        await ChangeAndSaveAsync(
            (db, s) =>
                db.Entry(s.VariableEndpoints.Single()).Property(x => x.Path).CurrentValue = PATH_2
        );

        Assert.Equal(1, StoredVersion());
    }

    [Fact]
    public async Task RemovingChild_IncrementsVersion()
    {
        await ChangeAndSaveAsync((db, s) => db.Remove(s.VariableEndpoints.Single()));

        Assert.Equal(1, StoredVersion());
    }

    [Fact]
    public async Task ModifyingConfiguration_IncrementsVersion()
    {
        await ChangeAndSaveAsync(
            (db, s) => db.Entry(s.Configuration).Property(x => x.UserName).CurrentValue = "engineer"
        );

        Assert.Equal(1, StoredVersion());
    }

    [Fact]
    public async Task RootAndChildrenChangedInOneSave_IncrementsOnce()
    {
        await ChangeAndSaveAsync(
            (db, s) =>
            {
                db.Entry<DataSource>(s).Property(x => x.Name).CurrentValue = "Line 2";
                s.AddVariableEndpoint(OpcUaDataSourceVariable.Create(PATH_2));
                s.AddVariableEndpoint(OpcUaDataSourceVariable.Create(PATH_3));
            }
        );

        Assert.Equal(1, StoredVersion());
    }

    [Fact]
    public async Task ConsecutiveSaves_IncrementByOne()
    {
        await ChangeAndSaveAsync(
            (_, s) => s.AddVariableEndpoint(OpcUaDataSourceVariable.Create(PATH_2))
        );
        await ChangeAndSaveAsync(
            (_, s) => s.AddVariableEndpoint(OpcUaDataSourceVariable.Create(PATH_3))
        );

        Assert.Equal(2, StoredVersion());
    }

    public static TheoryData<string> ConcurrentChanges => ["root", "child"];

    [Theory]
    [MemberData(nameof(ConcurrentChanges))]
    public async Task ConcurrentChangesToSameAggregate_SecondSaveConflicts(string secondChange)
    {
        await using AppDbContext first = _db.CreateContext();
        await using AppDbContext second = _db.CreateContext();
        OpcUaDataSource firstSource = Load(first, _id);
        OpcUaDataSource secondSource = Load(second, _id);

        // Different children / properties: no row-level conflict, but the same aggregate.
        firstSource.AddVariableEndpoint(OpcUaDataSourceVariable.Create(PATH_2));
        await first.SaveChangesAsync(Ct);

        if (secondChange == "root")
        {
            second.Entry<DataSource>(secondSource).Property(x => x.Name).CurrentValue = "Line 2";
        }
        else
        {
            secondSource.AddVariableEndpoint(OpcUaDataSourceVariable.Create(PATH_3));
        }

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync(Ct));
        Assert.Equal(1, StoredVersion());
    }

    [Fact]
    public async Task DeletingStaleAggregate_Conflicts()
    {
        await using AppDbContext stale = _db.CreateContext();
        OpcUaDataSource staleSource = Load(stale, _id);

        await ChangeAndSaveAsync(
            (_, s) => s.AddVariableEndpoint(OpcUaDataSourceVariable.Create(PATH_2))
        );

        stale.Remove(staleSource);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => stale.SaveChangesAsync(Ct));
    }

    [Fact]
    public async Task ExpectVersion_StaleClientVersion_Conflicts()
    {
        await ChangeAndSaveAsync(
            (_, s) => s.AddVariableEndpoint(OpcUaDataSourceVariable.Create(PATH_2))
        ); // now at 1

        await using AppDbContext db = _db.CreateContext();
        OpcUaDataSource source = Load(db, _id); // fresh load, but the client edited version 0
        db.ExpectVersion<DataSource>(source, expectedVersion: 0);
        source.AddVariableEndpoint(OpcUaDataSourceVariable.Create(PATH_3));

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync(Ct));
    }

    [Fact]
    public async Task ExpectVersion_CurrentClientVersion_Saves()
    {
        long version = await ChangeAndSaveAsync(
            (db, s) =>
            {
                db.ExpectVersion<DataSource>(s, expectedVersion: 0);
                s.AddVariableEndpoint(OpcUaDataSourceVariable.Create(PATH_2));
            }
        );

        Assert.Equal(1, version);
    }
}
