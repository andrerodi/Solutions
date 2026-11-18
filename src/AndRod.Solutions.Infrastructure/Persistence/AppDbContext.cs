using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Infrastructure.Persistence.Concurrency;
using AndRod.Solutions.Infrastructure.Persistence.Secrets;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace AndRod.Solutions.Infrastructure.Persistence;

public sealed class AppDbContext(
    DbContextOptions<AppDbContext> options,
    IDataProtectionProvider dataProtectionProvider
) : DbContext(options)
{
    /// <summary>Encrypts <see cref="Base.Domain.ValueObjects.Secret"/> columns.</summary>
    internal IDataProtector SecretProtector { get; } =
        dataProtectionProvider.CreateProtector(SecretValueConverter.PURPOSE);

    public DbSet<DataSource> EndpointSources => Set<DataSource>();
    public DbSet<DataTarget> DataTargets => Set<DataTarget>();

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
