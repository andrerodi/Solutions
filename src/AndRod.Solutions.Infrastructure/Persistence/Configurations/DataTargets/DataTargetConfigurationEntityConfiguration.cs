using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.DataTargets.Mqtt;
using AndRod.Solutions.Domain.DataTargets.RabbitMq;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AndRod.Solutions.Infrastructure.Persistence.Configurations.DataTargets;

internal sealed class DataTargetConfigurationEntityConfiguration
    : IEntityTypeConfiguration<DataTargetConfiguration>
{
    public void Configure(EntityTypeBuilder<DataTargetConfiguration> builder)
    {
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder
            .HasDiscriminator<string>("ConfigurationType")
            .HasValue<MqttDataTargetConfiguration>("Mqtt")
            .HasValue<RabbitMqDataTargetConfiguration>("RabbitMq");
    }
}

internal sealed class MqttDataTargetConfigurationEntityConfiguration
    : IEntityTypeConfiguration<MqttDataTargetConfiguration>
{
    public void Configure(EntityTypeBuilder<MqttDataTargetConfiguration> builder)
    {
        // Uri is stored as its string form via EF Core's built-in converter.
        // Sibling TPH types with a compatible BrokerUrl property share the same column.
        builder.Property(x => x.BrokerUrl).IsRequired();
        builder.Property(x => x.Topic).IsRequired();
    }
}

internal sealed class RabbitMqDataTargetConfigurationEntityConfiguration
    : IEntityTypeConfiguration<RabbitMqDataTargetConfiguration>
{
    public void Configure(EntityTypeBuilder<RabbitMqDataTargetConfiguration> builder)
    {
        // Uri is stored as its string form via EF Core's built-in converter.
        // Sibling TPH types with a compatible BrokerUrl property share the same column.
        builder.Property(x => x.BrokerUrl).IsRequired();

        builder
            .Property(x => x.Exchange)
            .HasMaxLength(RabbitMqDataTargetConfiguration.MaxNameLength)
            .IsRequired();

        builder
            .Property(x => x.RoutingKey)
            .HasMaxLength(RabbitMqDataTargetConfiguration.MaxNameLength)
            .IsRequired();
    }
}