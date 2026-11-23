using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.DataTargets.Mqtt;
using AndRod.Solutions.Domain.DataTargets.RabbitMq;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AndRod.Solutions.Infrastructure.Persistence.Configurations.DataTargets;

internal sealed class DataTargetConfigurationEntityConfiguration
    : IEntityTypeConfiguration<DataTargetConfiguration>
{
    /// <summary>The column every configuration type's broker URL is stored in.</summary>
    internal const string BROKER_URL_COLUMN = "BrokerUrl";

    public void Configure(EntityTypeBuilder<DataTargetConfiguration> builder)
    {
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.MinimumQuality).HasConversion<string>().HasMaxLength(20).IsRequired();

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
        // Sibling TPH types share one BrokerUrl column; the name must be explicit, EF would otherwise uniquify it.
        builder.Property(x => x.BrokerUrl).HasColumnName(DataTargetConfigurationEntityConfiguration.BROKER_URL_COLUMN).IsRequired();

        // Stored as one JSON column, e.g. [{"Kind":"Text","Text":"plant"},{"Kind":"SourceId","Text":null}].
        // Mapped via the backing field: complex collections must be IList<T>, the public property is read-only.
        builder.Ignore(x => x.TopicLevels);
        builder.ComplexCollection<List<MqttTopicLevel>, MqttTopicLevel>(
            "_topicLevels",
            levels =>
            {
                levels.ToJson("TopicLevels");
                levels.Property(l => l.Kind).HasConversion<string>();
            }
        );

        // Empty when rejected values are dropped.
        builder.Ignore(x => x.RejectedTopicLevels);
        builder.ComplexCollection<List<MqttTopicLevel>, MqttTopicLevel>(
            "_rejectedTopicLevels",
            levels =>
            {
                levels.ToJson("RejectedTopicLevels");
                levels.Property(l => l.Kind).HasConversion<string>();
            }
        );
    }
}

internal sealed class RabbitMqDataTargetConfigurationEntityConfiguration
    : IEntityTypeConfiguration<RabbitMqDataTargetConfiguration>
{
    public void Configure(EntityTypeBuilder<RabbitMqDataTargetConfiguration> builder)
    {
        // Uri is stored as its string form via EF Core's built-in converter.
        // Sibling TPH types share one BrokerUrl column; the name must be explicit, EF would otherwise uniquify it.
        builder.Property(x => x.BrokerUrl).HasColumnName(DataTargetConfigurationEntityConfiguration.BROKER_URL_COLUMN).IsRequired();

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