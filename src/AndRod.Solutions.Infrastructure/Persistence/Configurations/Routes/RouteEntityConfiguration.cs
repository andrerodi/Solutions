using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.Routes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AndRod.Solutions.Infrastructure.Persistence.Configurations.Routes;

internal sealed class RouteEntityConfiguration : IEntityTypeConfiguration<Route>
{
    internal const string ROUTE_ID = "RouteId";

    public void Configure(EntityTypeBuilder<Route> builder)
    {
        builder.HasKey(x => x.Id);

        // Ids are created in the domain (Guid v7). Without this, EF may treat an entity
        // with a set key as already existing and issue an UPDATE instead of an INSERT.
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.Name).HasMaxLength(100).IsRequired();
        builder.HasIndex(x => x.Name).IsUnique();

        // Child entities of the aggregate: always loaded and deleted together with the root.
        builder
            .HasMany(x => x.Sources)
            .WithOne()
            .HasForeignKey(ROUTE_ID)
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);

        builder
            .Navigation(x => x.Sources)
            .HasField("_sources")
            .UsePropertyAccessMode(PropertyAccessMode.Field)
            .AutoInclude();

        builder
            .HasMany(x => x.Targets)
            .WithOne()
            .HasForeignKey(ROUTE_ID)
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);

        builder
            .Navigation(x => x.Targets)
            .HasField("_targets")
            .UsePropertyAccessMode(PropertyAccessMode.Field)
            .AutoInclude();
    }
}

internal sealed class RouteSourceEntityConfiguration : IEntityTypeConfiguration<RouteSource>
{
    public void Configure(EntityTypeBuilder<RouteSource> builder)
    {
        builder.ToTable("RouteSources");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        // Reference to another aggregate: foreign key only, no navigation on either side, so
        // AggregateVersionInterceptor does not treat the route as part of the data source.
        // Restrict: a data source cannot be deleted while a route still reads from it.
        builder
            .HasOne<DataSource>()
            .WithMany()
            .HasForeignKey(x => x.SourceId)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);

        // Mirrors Route.AddSource ignoring duplicates.
        builder.HasIndex(RouteEntityConfiguration.ROUTE_ID, nameof(RouteSource.SourceId)).IsUnique();
    }
}

internal sealed class RouteTargetEntityConfiguration : IEntityTypeConfiguration<RouteTarget>
{
    public void Configure(EntityTypeBuilder<RouteTarget> builder)
    {
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        // Reference to another aggregate, see RouteSource.SourceId.
        // Restrict: a data target cannot be deleted while a route still sends to it.
        builder
            .HasOne<DataTarget>()
            .WithMany()
            .HasForeignKey(x => x.TargetId)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);

        // Mirrors Route.AddTarget ignoring duplicates.
        builder.HasIndex(RouteEntityConfiguration.ROUTE_ID, nameof(RouteTarget.TargetId)).IsUnique();
    }
}
