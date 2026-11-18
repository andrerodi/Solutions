using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AndRod.Solutions.Infrastructure.Persistence.Configurations.DataSources;

internal sealed class DataSourceConfigurationEntityConfiguration
    : IEntityTypeConfiguration<DataSourceConfiguration>
{
    public void Configure(EntityTypeBuilder<DataSourceConfiguration> builder)
    {
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder
            .HasDiscriminator<string>("ConfigurationType")
            .HasValue<OpcUaDataSourceConfiguration>("OpcUa");
    }
}

internal sealed class OpcUaEndpointSourceConfigurationEntityConfiguration
    : IEntityTypeConfiguration<OpcUaDataSourceConfiguration>
{
    public void Configure(EntityTypeBuilder<OpcUaDataSourceConfiguration> builder)
    {
        builder.Property(x => x.EndpointUrl).IsRequired();
        builder.Property(x => x.SecurityPolicy).IsRequired();
        builder.Property(x => x.UserName).IsRequired();
        // Encrypted at rest: AppDbContext applies SecretValueConverter to every Secret property.
        builder.Property(x => x.Password).IsRequired();
    }
}