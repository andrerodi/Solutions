using AndRod.Solutions.Domain.VariableEndpoints;
using AndRod.Solutions.Domain.VariableEndpoints.OpcUa;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AndRod.Solutions.Infrastructure.Persistence.Configurations;

internal sealed class VariableEndpointEntityConfiguration : IEntityTypeConfiguration<VariableEndpoint>
{
    public void Configure(EntityTypeBuilder<VariableEndpoint> builder)
    {
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.Path).HasMaxLength(200).IsRequired();

        // Mirrors the "no duplicate paths" rule of EndpointSourceValidator.
        builder
            .HasIndex(EndpointSourceEntityConfiguration.ENDPOINT_SOURCE_ID, nameof(VariableEndpoint.Path))
            .IsUnique();

        builder
            .HasDiscriminator<string>("EndpointType")
            .HasValue<OpcUaVariableEndpoint>("OpcUa");
    }
}
