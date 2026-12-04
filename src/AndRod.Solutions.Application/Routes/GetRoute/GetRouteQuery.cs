using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.Routes;
using Ardalis.Result;
using Mediator;

namespace AndRod.Solutions.Application.Routes.GetRoute;

/// <summary>Gets a route to edit it.</summary>
public sealed record GetRouteQuery(RouteId Id) : IQuery<Result<RouteDetails>>;

/// <summary>A route as edited on the setup page.</summary>
/// <param name="Version">Send it back with the update, so a concurrent edit is detected.</param>
public sealed record RouteDetails(
    RouteId Id,
    long Version,
    string Name,
    IReadOnlyList<DataSourceId> SourceIds,
    IReadOnlyList<DataTargetId> TargetIds
);
