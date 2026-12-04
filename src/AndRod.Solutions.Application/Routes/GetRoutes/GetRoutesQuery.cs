using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.Routes;
using Mediator;

namespace AndRod.Solutions.Application.Routes.GetRoutes;

/// <summary>Lists all routes for the setup page, ordered by name.</summary>
public sealed record GetRoutesQuery : IQuery<IReadOnlyList<RouteSummary>>;

/// <summary>A route as listed on the setup page.</summary>
public sealed record RouteSummary(
    RouteId Id,
    string Name,
    IReadOnlyList<RouteSourceSummary> Sources,
    IReadOnlyList<RouteTargetSummary> Targets
);

/// <summary>A data target a route sends to.</summary>
public sealed record RouteTargetSummary(DataTargetId Id, string Name);

/// <summary>A data source a route reads from.</summary>
public sealed record RouteSourceSummary(DataSourceId Id, string Name);
