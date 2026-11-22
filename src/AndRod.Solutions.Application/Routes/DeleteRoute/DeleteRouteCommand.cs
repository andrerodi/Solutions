using AndRod.Solutions.Domain.Routes;
using Ardalis.Result;
using Mediator;

namespace AndRod.Solutions.Application.Routes.DeleteRoute;

/// <summary>Deletes a route. Its data source and data targets stay.</summary>
public sealed record DeleteRouteCommand(RouteId Id) : ICommand<Result>;
