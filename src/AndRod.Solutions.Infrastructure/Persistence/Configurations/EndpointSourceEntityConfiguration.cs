using AndRod.Solutions.Domain.VariableEndpoints;
using AndRod.Solutions.Domain.VariableEndpoints.OpcUa;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AndRod.Solutions.Infrastructure.Persistence.Configurations;

internal sealed class EndpointSourceEntityConfiguration : IEntityTypeConfiguration<EndpointSource>
{
    internal const string ENDPOINT_SOURCE_ID = "EndpointSourceId";

    public void Configure(EntityTypeBuilder<EndpointSource> builder)
    {
        builder.HasKey(x => x.Id);

        // Ids are created in the domain (Guid v7). Without this, EF may treat an entity
        // with a set key as already existing and issue an UPDATE instead of an INSERT.
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.Name).HasMaxLength(100).IsRequired();
        builder.HasIndex(x => x.Name).IsUnique();

        builder
            .HasDiscriminator<string>("SourceType")
            .HasValue<OpcUaEndpointSource>("OpcUa");

        // Child entities of the aggregate: always loaded and deleted together with the root.
        builder
            .HasOne(x => x.Configuration)
            .WithOne()
            .HasForeignKey<EndpointSourceConfiguration>(ENDPOINT_SOURCE_ID)
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(x => x.Configuration).IsRequired().AutoInclude();

        builder
            .HasMany(x => x.VariableEndpoints)
            .WithOne()
            .HasForeignKey(ENDPOINT_SOURCE_ID)
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);
        builder
            .Navigation(x => x.VariableEndpoints)
            .HasField("_variableEndpoints")
            .UsePropertyAccessMode(PropertyAccessMode.Field)
            .AutoInclude();
    }
}

internal sealed class OpcUaEndpointSourceEntityConfiguration
    : IEntityTypeConfiguration<OpcUaEndpointSource>
{
    public void Configure(EntityTypeBuilder<OpcUaEndpointSource> builder)
    {
        // Typed convenience view over the base VariableEndpoints collection.
        builder.Ignore(x => x.OpcUaVariableEndpoints);
    }
}
