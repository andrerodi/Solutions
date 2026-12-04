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

    /// <summary>Whether all data sources and data targets a route refers to exist.</summary>
    /// <returns><see cref="ResultStatus.NotFound"/> naming each missing one.</returns>
    public static async Task<Result> CheckExistAsync(
        IAppDbContext db,
        IReadOnlyCollection<DataSourceId> sourceIds,
        IReadOnlyCollection<DataTargetId> targetIds,
        CancellationToken cancellationToken
    )
    {
        DataSourceId[] distinctSources = [.. sourceIds.Distinct()];

        List<DataSourceId> existingSources = await db
            .DataSources.Where(s => distinctSources.Contains(s.Id))
            .Select(s => s.Id)
            .ToListAsync(cancellationToken);

        DataTargetId[] distinctTargets = [.. targetIds.Distinct()];

        List<DataTargetId> existingTargets = await db
            .DataTargets.Where(t => distinctTargets.Contains(t.Id))
            .Select(t => t.Id)
            .ToListAsync(cancellationToken);

        string[] missing =
        [
            .. distinctSources.Except(existingSources).Select(id => $"Data source '{id}' does not exist."),
            .. distinctTargets.Except(existingTargets).Select(id => $"Data target '{id}' does not exist."),
        ];

        return missing.Length > 0 ? Result.NotFound(missing) : Result.Success();
    }
}
