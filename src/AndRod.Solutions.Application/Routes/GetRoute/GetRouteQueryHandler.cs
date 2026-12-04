using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Domain.Routes;
using Ardalis.Result;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Application.Routes.GetRoute;

internal sealed class GetRouteQueryHandler(IAppDbContext db) : IQueryHandler<GetRouteQuery, Result<RouteDetails>>
{
    public async ValueTask<Result<RouteDetails>> Handle(GetRouteQuery query, CancellationToken cancellationToken)
    {
        Route? route = await db.Routes.AsNoTracking().SingleOrDefaultAsync(r => r.Id == query.Id, cancellationToken);

        return route is null
            ? Result.NotFound($"Route '{query.Id}' does not exist.")
            : new RouteDetails(
                route.Id,
                route.Version,
                route.Name,
                [.. route.Sources.Select(s => s.SourceId)],
                [.. route.Targets.Select(t => t.TargetId)]
            );
    }
}
