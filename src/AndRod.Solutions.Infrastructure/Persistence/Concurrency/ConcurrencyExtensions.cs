using AndRod.Solutions.Base.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace AndRod.Solutions.Infrastructure.Persistence.Concurrency;

public static class ConcurrencyExtensions
{
    /// <summary>
    /// Declares which version the caller based its changes on (e.g. from an <c>If-Match</c> header or a DTO).
    /// Saving then fails with <see cref="DbUpdateConcurrencyException"/> if the stored aggregate has moved on,
    /// even if it was loaded fresh in this request.
    /// </summary>
    public static void ExpectVersion<TAggregate>(
        this DbContext context,
        TAggregate aggregate,
        long expectedVersion
    )
        where TAggregate : class, IAggregateRoot
    {
        context.Entry(aggregate).Property(nameof(IAggregateRoot.Version)).OriginalValue =
            expectedVersion;
    }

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
