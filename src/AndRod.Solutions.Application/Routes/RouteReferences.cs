using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataTargets;
using Ardalis.Result;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Application.Routes;

/// <summary>Checks shared by the route commands.</summary>
internal static class RouteReferences
{
    public static string NameConflictMessage(string name) => $"A route named '{name}' already exists.";

    /// <summary>Whether the data source and all data targets a route refers to exist.</summary>
    /// <returns><see cref="ResultStatus.NotFound"/> naming each missing one.</returns>
    public static async Task<Result> CheckExistAsync(
        IAppDbContext db,
        DataSourceId sourceId,
        IReadOnlyCollection<DataTargetId> targetIds,
        CancellationToken cancellationToken
    )
    {
        if (!await db.DataSources.AnyAsync(s => s.Id == sourceId, cancellationToken))
        {
            return Result.NotFound($"Data source '{sourceId}' does not exist.");
        }

        DataTargetId[] distinct = [.. targetIds.Distinct()];

        List<DataTargetId> existing = await db
            .DataTargets.Where(t => distinct.Contains(t.Id))
            .Select(t => t.Id)
            .ToListAsync(cancellationToken);

        DataTargetId[] missing = [.. distinct.Except(existing)];

        return missing.Length > 0
            ? Result.NotFound([.. missing.Select(id => $"Data target '{id}' does not exist.")])
            : Result.Success();
    }
}
