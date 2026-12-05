using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.Routes;

namespace AndRod.Solutions.Application.Routes.Running;

/// <summary>
/// A <see cref="DataSource"/> with every target the values of the source are sent to, as loaded for running.
/// </summary>
/// <param name="Source">The data source, connected once however many routes read from it.</param>
/// <param name="Targets">The targets of all its routes, each once, ordered by id.</param>
/// <param name="RouteNames">The routes that read from the source. Only for logs.</param>
/// <param name="RouteIds">The routes that read from the source, in the order of <paramref name="RouteNames"/>. Only for metrics.</param>
internal sealed record SourceDefinition(
    DataSource Source,
    IReadOnlyList<DataTarget> Targets,
    IReadOnlyList<string> RouteNames,
    IReadOnlyList<RouteId> RouteIds
)
{
    /// <summary>
    /// Groups the routes by data source. A route is skipped if any of its sources or targets is missing from
    /// the dictionaries; a source that is in no remaining route gets no definition.
    /// </summary>
    internal static IReadOnlyList<SourceDefinition> Group(
        IEnumerable<Route> routes,
        IReadOnlyDictionary<DataSourceId, DataSource> sources,
        IReadOnlyDictionary<DataTargetId, DataTarget> targets
    )
    {
        Dictionary<
            DataSourceId,
            (Dictionary<DataTargetId, DataTarget> Targets, List<string> RouteNames, List<RouteId> RouteIds)
        > grouped = [];

        foreach (Route route in routes)
        {
            if (
                !route.Sources.All(s => sources.ContainsKey(s.SourceId))
                || !route.Targets.All(t => targets.ContainsKey(t.TargetId))
            )
            {
                continue;
            }

            foreach (RouteSource routeSource in route.Sources)
            {
                if (!grouped.TryGetValue(routeSource.SourceId, out var group))
                {
                    group = ([], [], []);
                    grouped.Add(routeSource.SourceId, group);
                }

                foreach (RouteTarget routeTarget in route.Targets)
                {
                    group.Targets[routeTarget.TargetId] = targets[routeTarget.TargetId];
                }

                group.RouteNames.Add(route.Name);
                group.RouteIds.Add(route.Id);
            }
        }

        return
        [
            .. grouped.Select(g => new SourceDefinition(
                sources[g.Key],
                [.. g.Value.Targets.Values.OrderBy(t => t.Id.Value)],
                g.Value.RouteNames,
                g.Value.RouteIds
            )),
        ];
    }
}
