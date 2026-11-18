using AndRod.Solutions.Base.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;

namespace AndRod.Solutions.Infrastructure.Persistence.Concurrency;

/// <summary>
/// Aggregate-level optimistic concurrency. Before saving, every aggregate root whose root row
/// <b>or any child entity</b> was added, modified or deleted gets <see cref="IAggregateRoot.Version"/> incremented.
/// Because <c>Version</c> is a concurrency token, EF then issues
/// <c>UPDATE … SET Version = @new WHERE Id = @id AND Version = @original</c>, and a concurrent save
/// of the same aggregate fails with <see cref="DbUpdateConcurrencyException"/>.
/// </summary>
/// <remarks>
/// A plain concurrency token (or a database rowversion) is not enough: inserting or deleting a child
/// never touches the root row, so two users could change the same aggregate without a conflict.
/// </remarks>
internal sealed class AggregateVersionInterceptor : SaveChangesInterceptor
{
    public static readonly AggregateVersionInterceptor Instance = new();

    private AggregateVersionInterceptor() { }

    public override InterceptionResult<int> SavingChanges(
        DbContextEventData eventData,
        InterceptionResult<int> result
    )
    {
        BumpVersions(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default
    )
    {
        BumpVersions(eventData.Context);
        return ValueTask.FromResult(result);
    }

    private static void BumpVersions(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        context.ChangeTracker.DetectChanges();
        List<EntityEntry> tracked = [.. context.ChangeTracker.Entries()];

        HashSet<EntityEntry> changedRoots = new(ReferenceEqualityComparer.Instance);

        foreach (
            EntityEntry entry in tracked.Where(e =>
                e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted
            )
        )
        {
            if (FindAggregateRoot(entry, tracked) is { } root)
            {
                changedRoots.Add(root);
            }
        }

        foreach (EntityEntry root in changedRoots)
        {
            // New aggregates start at 0; deleted ones are still checked against their original version.
            if (root.State is not (EntityState.Unchanged or EntityState.Modified))
            {
                continue;
            }

            PropertyEntry version = root.Property(nameof(IAggregateRoot.Version));
            version.CurrentValue = (long)version.OriginalValue! + 1;
        }
    }

    /// <summary>Walks up the composition (principal has a navigation to the dependent) until it reaches an aggregate root.</summary>
    private static EntityEntry? FindAggregateRoot(EntityEntry entry, List<EntityEntry> tracked)
    {
        HashSet<EntityEntry> visited = new(ReferenceEqualityComparer.Instance);
        EntityEntry? current = entry;

        while (current is not null && visited.Add(current))
        {
            if (current.Entity is IAggregateRoot)
            {
                return current;
            }

            current = FindOwningPrincipal(current, tracked);
        }

        return null;
    }

    private static EntityEntry? FindOwningPrincipal(
        EntityEntry dependent,
        List<EntityEntry> tracked
    )
    {
        foreach (IForeignKey foreignKey in dependent.Metadata.GetForeignKeys())
        {
            // Only follow "parent has children" relationships, i.e. composition inside the aggregate.
            // References to other aggregates (by id, without a navigation from them) are ignored.
            if (foreignKey.PrincipalToDependent is null)
            {
                continue;
            }

            object?[] foreignKeyValues =
            [
                .. foreignKey.Properties.Select(p =>
                    dependent.State == EntityState.Deleted
                        ? dependent.Property(p.Name).OriginalValue
                        : dependent.Property(p.Name).CurrentValue
                ),
            ];

            if (foreignKeyValues.Any(v => v is null))
            {
                continue;
            }

            EntityEntry? principal = tracked.FirstOrDefault(candidate =>
                foreignKey.PrincipalEntityType.IsAssignableFrom(candidate.Metadata)
                && foreignKey
                    .PrincipalKey.Properties.Select(p => candidate.Property(p.Name).CurrentValue)
                    .SequenceEqual(foreignKeyValues)
            );

            if (principal is not null)
            {
                return principal;
            }
        }

        return null;
    }
}
