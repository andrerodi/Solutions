using AndRod.Solutions.Base.Domain.ValueObjects;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Domain.DataSources.S7Plus;
using AndRod.Solutions.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Infrastructure.Tests.Persistence;

public sealed class DataSourcePersistenceTests : IDisposable
{
    private const string PATH_1 = "opc.ua://plc-01.local:4840/ns2/Line1/Temperature";
    private const string PATH_2 = "opc.ua://plc-01.local:4840/ns2/Line1/Pressure";

    private readonly SqliteDb _db = new();

    public void Dispose() => _db.Dispose();

    private static OpcUaDataSource NewSource(string name = "Line 1")
    {
        OpcUaDataSource source = OpcUaDataSource.Create(
            name,
            OpcUaDataSourceConfiguration.Create(
                new Uri("opc.tcp://plc-01.local:4840"),
                "Basic256Sha256",
                "operator",
                Secret.Create("s3cret").Value
            )
        );
        source.AddVariableEndpoint(OpcUaDataSourceVariable.Create(PATH_1));
        return source;
    }

    private async Task<OpcUaDataSource> SaveAsync(OpcUaDataSource source)
    {
        await using AppDbContext db = _db.CreateContext();
        db.DataSources.Add(source);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return source;
    }

    private async Task<OpcUaDataSource> LoadAsync(AppDbContext db, DataSourceId id) =>
        (OpcUaDataSource)
            await db.DataSources.SingleAsync(
                x => x.Id == id,
                TestContext.Current.CancellationToken
            );

    [Fact]
    public async Task S7PlusDataSource_RoundTrips()
    {
        S7PlusDataSource original = S7PlusDataSource.Create(
            "PLC 1",
            S7PlusDataSourceConfiguration.Create(
                "plc-02.local",
                S7PlusSecurityMode.LegacyChallenge,
                "operator",
                Secret.Create("s3cret").Value,
                TimeSpan.FromMilliseconds(250),
                TimeSpan.FromSeconds(5)
            )
        );
        original.AddVariableEndpoint(S7PlusDataSourceVariable.Create("dbD_Recipe.Recipe.Steps[0]"));
        original.AddVariableEndpoint(S7PlusDataSourceVariable.Create("dbD_Recipe.Recipe.Name", "Recipe name"));
        await using (AppDbContext save = _db.CreateContext())
        {
            save.DataSources.Add(original);
            await save.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using AppDbContext db = _db.CreateContext();
        S7PlusDataSource loaded = Assert.IsType<S7PlusDataSource>(
            await db.DataSources.SingleAsync(
                x => x.Id == original.Id,
                TestContext.Current.CancellationToken
            )
        );

        Assert.NotSame(original, loaded);
        Assert.Equal("PLC 1", loaded.Name);
        Assert.Equal(original.Configuration.Id, loaded.Configuration.Id);
        Assert.Equal("plc-02.local", loaded.Configuration.Host);
        Assert.Equal(S7PlusSecurityMode.LegacyChallenge, loaded.Configuration.SecurityMode);
        Assert.Equal("operator", loaded.Configuration.UserName);
        Assert.Equal("s3cret", loaded.Configuration.Password.Value);
        Assert.Equal(TimeSpan.FromMilliseconds(250), loaded.Configuration.PollInterval);
        Assert.Equal(TimeSpan.FromSeconds(5), loaded.Configuration.MaxPollInterval);
        Assert.Equal(
            ["dbD_Recipe.Recipe.Name", "dbD_Recipe.Recipe.Steps[0]"],
            loaded.S7PlusVariableEndpoints.Select(x => x.Path).Order()
        );
        Assert.Contains(loaded.S7PlusVariableEndpoints, x => x.Name == "Recipe name");
    }

    [Fact]
    public async Task EmptyPassword_RoundTripsAsEmpty()
    {
        OpcUaDataSource original = await SaveAsync(OpcUaDataSource.Create("Line 1"));

        await using AppDbContext db = _db.CreateContext();
        OpcUaDataSource loaded = await LoadAsync(db, original.Id);

        Assert.Same(Secret.Empty, loaded.Configuration.Password);
    }

    [Fact]
    public async Task Rehydration_PreservesAllIdsAndState()
    {
        OpcUaDataSource original = await SaveAsync(NewSource());
        DataSourceVariableId endpointId = original.VariableEndpoints.Single().Id;

        await using AppDbContext db = _db.CreateContext();
        OpcUaDataSource loaded = await LoadAsync(db, original.Id);

        Assert.NotSame(original, loaded);
        Assert.Equal(original.Id, loaded.Id);
        Assert.Equal(original, loaded); // entity equality = same type + same id
        Assert.Equal("Line 1", loaded.Name);

        Assert.Equal(original.Configuration.Id, loaded.Configuration.Id);
        Assert.Equal(new Uri("opc.tcp://plc-01.local:4840"), loaded.Configuration.EndpointUrl);
        Assert.Equal("Basic256Sha256", loaded.Configuration.SecurityPolicy);
        Assert.Equal("operator", loaded.Configuration.UserName);
        Assert.Equal("s3cret", loaded.Configuration.Password.Value);

        DataSourceVariable endpoint = Assert.Single(loaded.VariableEndpoints);
        Assert.IsType<OpcUaDataSourceVariable>(endpoint);
        Assert.Equal(endpointId, endpoint.Id);
        Assert.Equal(PATH_1, endpoint.Path);
    }

    [Fact]
    public async Task AddingChildToRehydratedAggregate_IsInsertedNotUpdated()
    {
        OpcUaDataSource original = await SaveAsync(NewSource());

        await using (AppDbContext db = _db.CreateContext())
        {
            OpcUaDataSource loaded = await LoadAsync(db, original.Id);
            OpcUaDataSourceVariable added = OpcUaDataSourceVariable.Create(PATH_2);
            loaded.AddVariableEndpoint(added);

            db.ChangeTracker.DetectChanges();
            Assert.Equal(EntityState.Added, db.Entry(added).State);

            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using AppDbContext verify = _db.CreateContext();
        OpcUaDataSource reloaded = await LoadAsync(verify, original.Id);
        Assert.Equal(
            [PATH_1, PATH_2],
            reloaded.VariableEndpoints.Select(x => x.Path).Order().Reverse()
        );
    }

    [Fact]
    public async Task Keys_AreNeverGeneratedByTheDatabase()
    {
        await using AppDbContext db = _db.CreateContext();

        Assert.All(
            db.Model.GetEntityTypes()
                .Where(t => t.BaseType is null)
                .Select(t => t.FindPrimaryKey()!),
            key =>
                Assert.All(
                    key.Properties,
                    p =>
                        Assert.Equal(
                            Microsoft.EntityFrameworkCore.Metadata.ValueGenerated.Never,
                            p.ValueGenerated
                        )
                )
        );
    }

    [Fact]
    public async Task Ids_AreStoredAsPrimitiveGuids()
    {
        await using AppDbContext db = _db.CreateContext();

        var key = db
            .Model.FindEntityType(typeof(DataSource))!
            .FindPrimaryKey()!
            .Properties.Single();
        Assert.Equal(typeof(Guid), key.GetTypeMapping().Converter!.ProviderClrType);
    }

    [Fact]
    public async Task DuplicatePathWithinSource_IsRejectedByDatabase()
    {
        OpcUaDataSource original = await SaveAsync(NewSource());

        // The aggregate refuses a second variable with the same path, so it is inserted past it.
        await using AppDbContext db = _db.CreateContext();
        OpcUaDataSourceVariable duplicate = OpcUaDataSourceVariable.Create(PATH_1);
        db.Add(duplicate);
        db.Entry(duplicate).Property("DataSourceId").CurrentValue = original.Id;

        await Assert.ThrowsAsync<DbUpdateException>(
            () => db.SaveChangesAsync(TestContext.Current.CancellationToken)
        );
    }

    [Fact]
    public async Task DeletingAggregate_CascadesToChildren()
    {
        OpcUaDataSource original = await SaveAsync(NewSource());

        await using (AppDbContext db = _db.CreateContext())
        {
            db.Remove(await LoadAsync(db, original.Id));
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using AppDbContext verify = _db.CreateContext();
        Assert.Equal(
            0,
            await verify.Set<DataSourceVariable>().CountAsync(TestContext.Current.CancellationToken)
        );
        Assert.Equal(
            0,
            await verify
                .Set<DataSourceConfiguration>()
                .CountAsync(TestContext.Current.CancellationToken)
        );
    }
}