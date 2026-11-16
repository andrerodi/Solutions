using AndRod.Solutions.Base.Domain.ValueObjects;
using AndRod.Solutions.Domain.VariableEndpoints;
using AndRod.Solutions.Domain.VariableEndpoints.OpcUa;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AndRod.Solutions.Infrastructure.Persistence.Configurations;

internal sealed class EndpointSourceConfigurationEntityConfiguration
    : IEntityTypeConfiguration<EndpointSourceConfiguration>
{
    public void Configure(EntityTypeBuilder<EndpointSourceConfiguration> builder)
    {
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder
            .HasDiscriminator<string>("ConfigurationType")
            .HasValue<OpcUaEndpointSourceConfiguration>("OpcUa");
    }
}

internal sealed class OpcUaEndpointSourceConfigurationEntityConfiguration
    : IEntityTypeConfiguration<OpcUaEndpointSourceConfiguration>
{
    public void Configure(EntityTypeBuilder<OpcUaEndpointSourceConfiguration> builder)
    {
        builder.Property(x => x.EndpointUrl).IsRequired();
        builder.Property(x => x.SecurityPolicy).IsRequired();
        builder.Property(x => x.UserName).IsRequired();
        builder
            .Property(x => x.PasswordHash)
            .HasConversion(hash => hash.Value, value => PasswordHash.FromHash(value))
            .IsRequired();
    }
}
