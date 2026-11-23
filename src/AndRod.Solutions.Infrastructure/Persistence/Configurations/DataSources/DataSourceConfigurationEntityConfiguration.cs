using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Domain.DataSources.S7Plus;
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
            .HasValue<OpcUaDataSourceConfiguration>("OpcUa")
            .HasValue<S7PlusDataSourceConfiguration>("S7Plus");
    }
}

internal sealed class OpcUaDataSourceConfigurationEntityConfiguration
    : IEntityTypeConfiguration<OpcUaDataSourceConfiguration>
{
    public void Configure(EntityTypeBuilder<OpcUaDataSourceConfiguration> builder)
    {
        builder.Property(x => x.EndpointUrl).IsRequired();
        builder.Property(x => x.SecurityPolicy).IsRequired();
        // Explicit names keep the column shared with the S7comm-Plus configuration (shared TPH table).
        builder.Property(x => x.UserName).HasColumnName("UserName").IsRequired();
        // Encrypted at rest: AppDbContext applies SecretValueConverter to every Secret property.
        builder.Property(x => x.Password).HasColumnName("Password").IsRequired();
    }
}

internal sealed class S7PlusDataSourceConfigurationEntityConfiguration
    : IEntityTypeConfiguration<S7PlusDataSourceConfiguration>
{
    public void Configure(EntityTypeBuilder<S7PlusDataSourceConfiguration> builder)
    {
        builder.Property(x => x.Host).IsRequired();
        builder.Property(x => x.SecurityMode).HasConversion<string>().IsRequired();
        // Same columns as the OPC UA configuration (shared TPH table).
        builder.Property(x => x.UserName).HasColumnName("UserName").IsRequired();
        // Encrypted at rest: AppDbContext applies SecretValueConverter to every Secret property.
        builder.Property(x => x.Password).HasColumnName("Password").IsRequired();
        builder.Property(x => x.PollInterval).IsRequired();
        builder.Property(x => x.MaxPollInterval).IsRequired();
    }
}
