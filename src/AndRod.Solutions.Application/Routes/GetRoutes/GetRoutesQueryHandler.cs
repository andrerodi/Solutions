using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.Routes;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Application.Routes.GetRoutes;

internal sealed class GetRoutesQueryHandler(IAppDbContext db)
    : IQueryHandler<GetRoutesQuery, IReadOnlyList<RouteSummary>>
{
    public async ValueTask<IReadOnlyList<RouteSummary>> Handle(
        GetRoutesQuery query,
        CancellationToken cancellationToken
    )
    {
        List<Route> routes = await db.Routes.AsNoTracking().ToListAsync(cancellationToken);
        Dictionary<DataSourceId, string> sourceNames = await db
            .DataSources.AsNoTracking()
            .IgnoreAutoIncludes()
            .ToDictionaryAsync(s => s.Id, s => s.Name, cancellationToken);
        Dictionary<DataTargetId, string> targetNames = await db
            .DataTargets.AsNoTracking()
            .IgnoreAutoIncludes()
            .ToDictionaryAsync(t => t.Id, t => t.Name, cancellationToken);

        return
        [
            .. routes
                .Select(route => new RouteSummary(
                    route.Id,
                    route.Name,
                    [
                        .. route
                            .Sources.Select(s => new RouteSourceSummary(
                                s.SourceId,
                                sourceNames.GetValueOrDefault(s.SourceId, s.SourceId.ToString())
                            ))
                            .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase),
                    ],
                    [
                        .. route
                            .Targets.Select(t => new RouteTargetSummary(
                                t.TargetId,
                                targetNames.GetValueOrDefault(t.TargetId, t.TargetId.ToString())
                            ))
                            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase),
                    ]
                ))
                .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase),
        ];
    }
}
