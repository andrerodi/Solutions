using AndRod.Solutions.Base.Domain.ValueObjects;
using AndRod.Solutions.Domain.VariableEndpoints;
using AndRod.Solutions.Domain.VariableEndpoints.OpcUa;
using AndRod.Solutions.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Infrastructure.Tests.Persistence;

public sealed class EndpointSourcePersistenceTests : IDisposable
{
    private const string PATH_1 = "opc.ua://plc-01.local:4840/ns2/Line1/Temperature";
    private const string PATH_2 = "opc.ua://plc-01.local:4840/ns2/Line1/Pressure";

    private readonly SqliteDb _db = new();

    public void Dispose() => _db.Dispose();

    private static OpcUaEndpointSource NewSource(string name = "Line 1")
    {
        OpcUaEndpointSource source = OpcUaEndpointSource.Create(
            name,
            OpcUaEndpointSourceConfiguration.Create(
                new Uri("opc.tcp://plc-01.local:4840"),
                PasswordHash.FromHash("hash")
            )
        );
        source.AddVariableEndpoint(OpcUaVariableEndpoint.Create(PATH_1));
        return source;
    }

    private async Task<OpcUaEndpointSource> SaveAsync(OpcUaEndpointSource source)
    {
        await using AppDbContext db = _db.CreateContext();
        db.EndpointSources.Add(source);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return source;
    }

    private async Task<OpcUaEndpointSource> LoadAsync(AppDbContext db, EndpointSourceId id) =>
        (OpcUaEndpointSource)await db.EndpointSources.SingleAsync(x => x.Id == id, TestContext.Current.CancellationToken);

    [Fact]
    public async Task Rehydration_PreservesAllIdsAndState()
    {
        OpcUaEndpointSource original = await SaveAsync(NewSource());
        VariableEndpointId endpointId = original.VariableEndpoints.Single().Id;

        await using AppDbContext db = _db.CreateContext();
        OpcUaEndpointSource loaded = await LoadAsync(db, original.Id);

        Assert.NotSame(original, loaded);
        Assert.Equal(original.Id, loaded.Id);
        Assert.Equal(original, loaded); // entity equality = same type + same id
        Assert.Equal("Line 1", loaded.Name);

        Assert.Equal(original.Configuration.Id, loaded.Configuration.Id);
        Assert.Equal(new Uri("opc.tcp://plc-01.local:4840"), loaded.Configuration.EndpointUrl);
        Assert.Equal(PasswordHash.FromHash("hash"), loaded.Configuration.PasswordHash);

        VariableEndpoint endpoint = Assert.Single(loaded.VariableEndpoints);
        Assert.IsType<OpcUaVariableEndpoint>(endpoint);
        Assert.Equal(endpointId, endpoint.Id);
        Assert.Equal(PATH_1, endpoint.Path);
    }

    [Fact]
    public async Task AddingChildToRehydratedAggregate_IsInsertedNotUpdated()
    {
        OpcUaEndpointSource original = await SaveAsync(NewSource());

        await using (AppDbContext db = _db.CreateContext())
        {
            OpcUaEndpointSource loaded = await LoadAsync(db, original.Id);
            OpcUaVariableEndpoint added = OpcUaVariableEndpoint.Create(PATH_2);
            loaded.AddVariableEndpoint(added);

            db.ChangeTracker.DetectChanges();
            Assert.Equal(EntityState.Added, db.Entry(added).State);

            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using AppDbContext verify = _db.CreateContext();
        OpcUaEndpointSource reloaded = await LoadAsync(verify, original.Id);
        Assert.Equal([PATH_1, PATH_2], reloaded.VariableEndpoints.Select(x => x.Path).Order().Reverse());
    }

    [Fact]
    public async Task Keys_AreNeverGeneratedByTheDatabase()
    {
        await using AppDbContext db = _db.CreateContext();

        Assert.All(
            db.Model.GetEntityTypes().Where(t => t.BaseType is null).Select(t => t.FindPrimaryKey()!),
            key => Assert.All(key.Properties, p => Assert.Equal(Microsoft.EntityFrameworkCore.Metadata.ValueGenerated.Never, p.ValueGenerated))
        );
    }

    [Fact]
    public async Task Ids_AreStoredAsPrimitiveGuids()
    {
        await using AppDbContext db = _db.CreateContext();

        var key = db.Model.FindEntityType(typeof(EndpointSource))!.FindPrimaryKey()!.Properties.Single();
        Assert.Equal(typeof(Guid), key.GetTypeMapping().Converter!.ProviderClrType);
    }

    [Fact]
    public async Task DuplicatePathWithinSource_IsRejectedByDatabase()
    {
        OpcUaEndpointSource source = NewSource();
        source.AddVariableEndpoint(OpcUaVariableEndpoint.Create(PATH_1));

        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(source));
    }

    [Fact]
    public async Task DeletingAggregate_CascadesToChildren()
    {
        OpcUaEndpointSource original = await SaveAsync(NewSource());

        await using (AppDbContext db = _db.CreateContext())
        {
            db.Remove(await LoadAsync(db, original.Id));
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using AppDbContext verify = _db.CreateContext();
        Assert.Equal(0, await verify.Set<VariableEndpoint>().CountAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0, await verify.Set<EndpointSourceConfiguration>().CountAsync(TestContext.Current.CancellationToken));
    }
}
