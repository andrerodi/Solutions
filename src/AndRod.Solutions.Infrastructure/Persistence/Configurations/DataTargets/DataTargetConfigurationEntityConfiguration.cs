using System.Linq.Expressions;
using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.DataTargets.Mqtt;
using AndRod.Solutions.Domain.DataTargets.RabbitMq;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AndRod.Solutions.Infrastructure.Persistence.Configurations.DataTargets;

internal sealed class DataTargetConfigurationEntityConfiguration : IEntityTypeConfiguration<DataTargetConfiguration>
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

    /// <summary>Maps the broker URL of a configuration type to the column all of them share.</summary>
    /// <remarks>
    /// <see cref="Uri"/> is stored as its string form via EF Core's built-in converter. The column name must be
    /// explicit: EF would otherwise give each sibling TPH type a column of its own.
    /// </remarks>
    internal static void MapBrokerUrl<T>(EntityTypeBuilder<T> builder, Expression<Func<T, Uri>> brokerUrl)
        where T : DataTargetConfiguration => builder.Property(brokerUrl).HasColumnName(BROKER_URL_COLUMN).IsRequired();
}

internal sealed class MqttDataTargetConfigurationEntityConfiguration
    : IEntityTypeConfiguration<MqttDataTargetConfiguration>
{
    public void Configure(EntityTypeBuilder<MqttDataTargetConfiguration> builder)
    {
        DataTargetConfigurationEntityConfiguration.MapBrokerUrl(builder, x => x.BrokerUrl);

        MapTopicLevels(builder, nameof(MqttDataTargetConfiguration.TopicLevels), "_topicLevels");
        // Empty when rejected values are dropped.
        MapTopicLevels(builder, nameof(MqttDataTargetConfiguration.RejectedTopicLevels), "_rejectedTopicLevels");
    }

    /// <summary>
    /// Stores a list of topic levels as one JSON column named <paramref name="property"/>, e.g.
    /// <c>[{"Kind":"Text","Text":"plant"},{"Kind":"SourceId","Text":null}]</c>.
    /// </summary>
    /// <remarks>
    /// Mapped via the backing <paramref name="field"/>: complex collections must be <see cref="IList{T}"/>, and the
    /// public property is read-only.
    /// </remarks>
    private static void MapTopicLevels(
        EntityTypeBuilder<MqttDataTargetConfiguration> builder,
        string property,
        string field
    )
    {
        builder.Ignore(property);
        builder.ComplexCollection<List<MqttTopicLevel>, MqttTopicLevel>(
            field,
            levels =>
            {
                levels.ToJson(property);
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
        DataTargetConfigurationEntityConfiguration.MapBrokerUrl(builder, x => x.BrokerUrl);

        builder.Property(x => x.Exchange).HasMaxLength(RabbitMqDataTargetConfiguration.MaxNameLength).IsRequired();

        builder.Property(x => x.RoutingKey).HasMaxLength(RabbitMqDataTargetConfiguration.MaxNameLength).IsRequired();
    }
}
