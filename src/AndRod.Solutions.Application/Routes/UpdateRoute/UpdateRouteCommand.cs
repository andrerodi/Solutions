using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.Routes;
using Ardalis.Result;
using FluentValidation;
using Mediator;

namespace AndRod.Solutions.Application.Routes.UpdateRoute;

/// <summary>Changes the name, data source and data targets of a route.</summary>
/// <param name="Version">The version the edit is based on, see <c>RouteDetails.Version</c>.</param>
/// <param name="TargetIds">All targets the route sends to afterwards.</param>
public sealed record UpdateRouteCommand(
    RouteId Id,
    long Version,
    string Name,
    DataSourceId SourceId,
    IReadOnlyCollection<DataTargetId> TargetIds
) : ICommand<Result>;

internal sealed class UpdateRouteCommandValidator : AbstractValidator<UpdateRouteCommand>
{
    public UpdateRouteCommandValidator()
    {
        RuleFor(x => x.Name).NotEmpty().WithMessage("Route name must not be empty.");

        RuleFor(x => x.SourceId)
            .Must(id => id.IsInitialized())
            .WithMessage("Route source is required.");

        RuleFor(x => x.TargetIds)
            .NotEmpty()
            .WithMessage("Route must have at least one target.");

        RuleForEach(x => x.TargetIds)
            .Must(id => id.IsInitialized())
            .WithMessage("Route target is required.");
    }
}
