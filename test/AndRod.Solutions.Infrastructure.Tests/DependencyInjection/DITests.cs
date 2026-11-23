using AndRod.Solutions.Infrastructure.DependencyInjection;
using AndRod.Solutions.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AndRod.Solutions.Infrastructure.Tests.DependencyInjection;

public sealed class DITests : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly KeyStorageTestEnvironment _env = new();

    public DITests() => _connection.Open();

    public void Dispose()
    {
        _connection.Dispose();
        _env.Dispose();
    }

    private DataProtectionKeyOptions KeyOptions() =>
        new()
        {
            Storage = KeyStorageKind.FileSystem,
            KeyDirectory = _env.KeyDirectory,
            Protection = KeyProtectionKind.Certificate,
            Certificate = _env.CreateCertificate("current"),
        };

    [Fact]
    public void AddInfrastructure_ResolvesDbContextAndDataProtection()
    {
        using ServiceProvider provider = new ServiceCollection()
            .AddInfrastructure(o => o.UseSqlite(_connection), KeyOptions())
            .BuildServiceProvider();
        using IServiceScope scope = provider.CreateScope();

        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IDataProtectionProvider>());
        db.Database.Migrate();
        Assert.NotEmpty(db.Database.GetAppliedMigrations());
    }

    [Fact]
    public void AddInfrastructure_InvokesDataProtectionConfiguration()
    {
        bool invoked = false;

        new ServiceCollection().AddInfrastructure(
            o => o.UseSqlite(_connection),
            KeyOptions(),
            _ => invoked = true
        );

        Assert.True(invoked);
    }

    [Fact]
    public void AddInfrastructure_NullDbContextConfiguration_Throws()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new ServiceCollection().AddInfrastructure(null!, KeyOptions())
        );
    }

    [Fact]
    public void AddInfrastructure_NullKeyOptions_Throws()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new ServiceCollection().AddInfrastructure(o => o.UseSqlite(_connection), null!)
        );
    }
}
