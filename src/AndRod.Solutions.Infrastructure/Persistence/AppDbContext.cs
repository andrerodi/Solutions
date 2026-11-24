using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Base.Domain.Entities;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.Routes;
using AndRod.Solutions.Infrastructure.Persistence.Concurrency;
using AndRod.Solutions.Infrastructure.Persistence.Secrets;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace AndRod.Solutions.Infrastructure.Persistence;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options, IDataProtectionProvider dataProtectionProvider)
    : DbContext(options),
        IAppDbContext
{
    /// <summary>
    /// The provider the <see cref="SecretProtector"/> is created from. It is a singleton in production,
    /// so it identifies the model in <see cref="SecretProtectorModelCacheKeyFactory"/>.
    /// </summary>
    internal IDataProtectionProvider DataProtectionProvider { get; } = dataProtectionProvider;

    /// <summary>Encrypts <see cref="Base.Domain.ValueObjects.Secret"/> columns.</summary>
    internal IDataProtector SecretProtector { get; } =
        dataProtectionProvider.CreateProtector(SecretValueConverter.PURPOSE);

    public DbSet<DataSource> DataSources => Set<DataSource>();
    public DbSet<DataTarget> DataTargets => Set<DataTarget>();
    public DbSet<Route> Routes => Set<Route>();

    /// <summary>
    /// Declares which version the caller based its changes on, e.g. from a DTO. Saving then fails with
    /// <see cref="DbUpdateConcurrencyException"/> if the stored aggregate has moved on, even if it was loaded fresh in
    /// this request.
    /// </summary>
    public void ExpectVersion(IAggregateRoot aggregate, long expectedVersion) =>
        Entry(aggregate).Property(nameof(IAggregateRoot.Version)).OriginalValue = expectedVersion;

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        // Registered here (not in DI) so aggregate versioning can never be forgotten.
        optionsBuilder.AddInterceptors(AggregateVersionInterceptor.Instance);

        // The model depends on the secret protector, see SecretProtectorModelCacheKeyFactory.
        optionsBuilder.ReplaceService<IModelCacheKeyFactory, SecretProtectorModelCacheKeyFactory>();
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Maps every strongly typed id to its primitive column type, for keys, foreign keys and queries.
        configurationBuilder.RegisterAllInVogenEfCoreConverters();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
        modelBuilder.ApplyAggregateVersionConvention();
        modelBuilder.ApplySecretProtection(SecretProtector);
    }
}
