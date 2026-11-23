using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Domain.DataSources.S7Plus;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AndRod.Solutions.Infrastructure.Persistence.Configurations.DataSources;

internal sealed class DataSourceEntityConfiguration : IEntityTypeConfiguration<DataSource>
{
    internal const string DATA_SOURCE_ID = "DataSourceId";

    public void Configure(EntityTypeBuilder<DataSource> builder)
    {
        builder.HasKey(x => x.Id);

        // Ids are created in the domain (Guid v7). Without this, EF may treat an entity
        // with a set key as already existing and issue an UPDATE instead of an INSERT.
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.Name).HasMaxLength(100).IsRequired();
        builder.HasIndex(x => x.Name).IsUnique();

        builder
            .HasDiscriminator<string>("SourceType")
            .HasValue<OpcUaDataSource>("OpcUa")
            .HasValue<S7PlusDataSource>("S7Plus");

        // Child entities of the aggregate: always loaded and deleted together with the root.
        builder
            .HasOne(x => x.Configuration)
            .WithOne()
            .HasForeignKey<DataSourceConfiguration>(DATA_SOURCE_ID)
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(x => x.Configuration).IsRequired().AutoInclude();

        builder
            .HasMany(x => x.VariableEndpoints)
            .WithOne()
            .HasForeignKey(DATA_SOURCE_ID)
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);

        builder
            .Navigation(x => x.VariableEndpoints)
            .HasField("_variableEndpoints")
            .UsePropertyAccessMode(PropertyAccessMode.Field)
            .AutoInclude();
    }
}

internal sealed class OpcUaDataSourceEntityConfiguration
    : IEntityTypeConfiguration<OpcUaDataSource>
{
    public void Configure(EntityTypeBuilder<OpcUaDataSource> builder)
    {
        // Typed convenience view over the base VariableEndpoints collection.
        builder.Ignore(x => x.OpcUaVariableEndpoints);
    }
}

internal sealed class S7PlusDataSourceEntityConfiguration
    : IEntityTypeConfiguration<S7PlusDataSource>
{
    public void Configure(EntityTypeBuilder<S7PlusDataSource> builder)
    {
        // Typed convenience view over the base VariableEndpoints collection.
        builder.Ignore(x => x.S7PlusVariableEndpoints);
    }
}
