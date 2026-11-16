using AndRod.Solutions.Domain.VariableEndpoints;
using AndRod.Solutions.Infrastructure.Persistence.Concurrency;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Infrastructure.Persistence;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<EndpointSource> EndpointSources => Set<EndpointSource>();

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        // Registered here (not in DI) so aggregate versioning can never be forgotten.
        optionsBuilder.AddInterceptors(AggregateVersionInterceptor.Instance);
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
    }
}
