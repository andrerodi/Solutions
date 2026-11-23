using AndRod.Solutions.Base.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace AndRod.Solutions.Infrastructure.Persistence.Concurrency;

internal static class ConcurrencyExtensions
{
    /// <summary>Marks <see cref="IAggregateRoot.Version"/> as the concurrency token of every aggregate root.</summary>
    internal static ModelBuilder ApplyAggregateVersionConvention(this ModelBuilder modelBuilder)
    {
        IEnumerable<IMutableEntityType> roots =
        [
            .. modelBuilder
                .Model.GetEntityTypes()
                .Where(t =>
                    t.BaseType is null && typeof(IAggregateRoot).IsAssignableFrom(t.ClrType)
                ),
        ];

        foreach (IMutableEntityType root in roots)
        {
            modelBuilder
                .Entity(root.ClrType)
                .Property(nameof(IAggregateRoot.Version))
                .IsConcurrencyToken();
        }

        return modelBuilder;
    }
}
