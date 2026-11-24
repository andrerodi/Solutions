using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.DataTargets.Mqtt;
using AndRod.Solutions.Domain.DataTargets.RabbitMq;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AndRod.Solutions.Infrastructure.Persistence.Configurations.DataTargets;

internal sealed class DataTargetEntityConfiguration : IEntityTypeConfiguration<DataTarget>
{
    internal const string DATA_TARGET_ID = "DataTargetId";

    public void Configure(EntityTypeBuilder<DataTarget> builder)
    {
        builder.HasKey(x => x.Id);

        // Ids are created in the domain (Guid v7). Without this, EF may treat an entity
        // with a set key as already existing and issue an UPDATE instead of an INSERT.
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.Name).HasMaxLength(100).IsRequired();
        builder.HasIndex(x => x.Name).IsUnique();

        builder
            .HasDiscriminator<string>("TargetType")
            .HasValue<MqttDataTarget>("Mqtt")
            .HasValue<RabbitMqDataTarget>("RabbitMq");

        // Child entity of the aggregate: always loaded and deleted together with the root.
        builder
            .HasOne(x => x.Configuration)
            .WithOne()
            .HasForeignKey<DataTargetConfiguration>(DATA_TARGET_ID)
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);

        builder.Navigation(x => x.Configuration).IsRequired().AutoInclude();
    }
}
