using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Infrastructure.DependencyInjection;
using AndRod.Solutions.Infrastructure.Persistence;
using Mediator;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Secret = AndRod.Solutions.Base.Domain.ValueObjects.Secret;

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
        using ServiceProvider provider = BuildProvider();
        using IServiceScope scope = provider.CreateScope();

        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IDataProtectionProvider>());
        db.Database.Migrate();
        Assert.NotEmpty(db.Database.GetAppliedMigrations());
    }

    private ServiceProvider BuildProvider(Action<IServiceCollection>? configure = null)
    {
        ServiceCollection services = new();
        configure?.Invoke(services);
        return services.AddInfrastructure(o => o.UseSqlite(_connection), KeyOptions()).BuildServiceProvider();
    }

    [Fact]
    public void AddInfrastructure_AddsDomainEventDispatchInterceptor()
    {
        INotificationHandler<DataSourceVariableAddedDomainEvent> handler = Substitute.For<
            INotificationHandler<DataSourceVariableAddedDomainEvent>
        >();
        using ServiceProvider provider = BuildProvider(s => s.AddSingleton(handler));
        using IServiceScope scope = provider.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Database.Migrate();
        OpcUaDataSource source = OpcUaDataSource.Create(
            "Line 1",
            OpcUaDataSourceConfiguration.Create(
                new Uri("opc.tcp://plc-01.local:4840"),
                "Basic256Sha256",
                "operator",
                Secret.Create("s3cret").Value
            )
        );
        source.AddVariableEndpoint(OpcUaDataSourceVariable.Create("opc.ua://plc-01.local:4840/ns2/Line1/Temperature"));
        db.Add(source);

        db.SaveChanges();

        handler
            .Received(1)
            .Handle(
                Arg.Is<DataSourceVariableAddedDomainEvent>(e => e.SourceId == source.Id),
                Arg.Any<CancellationToken>()
            );
    }

    [Fact]
    public void ManyScopes_DoNotThrow()
    {
        using ServiceProvider provider = BuildProvider();
        using (IServiceScope scope = provider.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.Migrate();
        }

        // EF throws ManyServiceProvidersCreatedWarning by default if each context builds its own internal provider.
        for (int i = 0; i < 30; i++)
        {
            using IServiceScope scope = provider.CreateScope();
            Assert.Equal(0, scope.ServiceProvider.GetRequiredService<AppDbContext>().DataSources.Count());
        }
    }

    [Fact]
    public void AddInfrastructure_InvokesDataProtectionConfiguration()
    {
        bool invoked = false;

        new ServiceCollection().AddInfrastructure(o => o.UseSqlite(_connection), KeyOptions(), _ => invoked = true);

        Assert.True(invoked);
    }

    [Fact]
    public void AddInfrastructure_NullDbContextConfiguration_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => new ServiceCollection().AddInfrastructure(null!, KeyOptions()));
    }

    [Fact]
    public void AddInfrastructure_NullKeyOptions_Throws()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new ServiceCollection().AddInfrastructure(o => o.UseSqlite(_connection), null!)
        );
    }
}
