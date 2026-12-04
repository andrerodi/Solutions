using AndRod.Solutions.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using AndRod.Solutions.Domain.Routes;

namespace AndRod.Solutions.Infrastructure.Tests.Persistence;

public sealed class MigrationTests : IDisposable
{
    private readonly SqliteDb _db = new();

    public void Dispose() => _db.Dispose();

    /// <summary>
    /// Fails when the model was changed without a migration. Add one with
    /// <c>dotnet dotnet-ef migrations add &lt;Name&gt; --project src/AndRod.Solutions.Infrastructure --context AppDbContext --output-dir Persistence/Migrations</c>.
    /// </summary>
    [Fact]
    public void Model_HasNoChangesWithoutAMigration()
    {
        using AppDbContext db = _db.CreateContext();

        Assert.False(db.Database.HasPendingModelChanges());
    }

    [Fact]
    public void Migrate_AppliesEveryMigration()
    {
        using AppDbContext db = _db.CreateContext();

        Assert.Empty(db.Database.GetPendingMigrations());
        Assert.Equal(db.Database.GetMigrations(), db.Database.GetAppliedMigrations());
    }

    [Fact]
    public async Task Migrate_CopiesEachRoutesSourceIntoRouteSources()
    {
        // Own connection: SqliteDb has already applied every migration.
        await using SqliteConnection connection = new("Data Source=:memory:");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        DbContextOptions<AppDbContext> options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;
        await using AppDbContext db = new(options, SqliteDb.DataProtection);
        IMigrator migrator = db.GetService<IMigrator>();

        await migrator.MigrateAsync("20261123233620_AddS7PlusDataSources", TestContext.Current.CancellationToken);

        Guid sourceId = Guid.CreateVersion7();
        Guid targetId = Guid.CreateVersion7();
        Guid routeId = Guid.CreateVersion7();
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO DataSources (Id, Name, SourceType, Version) VALUES ({0}, 'Line 1', 'OpcUa', 0);
            INSERT INTO DataTargets (Id, Name, TargetType, Version) VALUES ({1}, 'Broker', 'Mqtt', 0);
            INSERT INTO Routes (Id, Name, SourceId, Version) VALUES ({2}, 'Line 1 to broker', {0}, 0);
            INSERT INTO RouteTarget (Id, TargetId, RouteId) VALUES ({3}, {1}, {2});
            """,
            [sourceId, targetId, routeId, Guid.CreateVersion7()],
            TestContext.Current.CancellationToken
        );

        await migrator.MigrateAsync(cancellationToken: TestContext.Current.CancellationToken);

        Route route = await db.Routes.SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(sourceId, route.Sources.Single().SourceId.Value);
        Assert.Equal(targetId, route.Targets.Single().TargetId.Value);
    }
}
