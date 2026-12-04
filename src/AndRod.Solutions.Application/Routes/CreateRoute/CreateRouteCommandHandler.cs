using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Domain.Routes;
using Ardalis.Result;
using Ardalis.Result.FluentValidation;
using FluentValidation;
using FluentValidation.Results;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Application.Routes.CreateRoute;

internal sealed class CreateRouteCommandHandler(IAppDbContext db, IValidator<Route> validator)
    : ICommandHandler<CreateRouteCommand, Result<RouteId>>
{
    public async ValueTask<Result<RouteId>> Handle(CreateRouteCommand command, CancellationToken cancellationToken)
    {
        string name = command.Name.Trim();

        if (await NameTakenAsync(name, cancellationToken))
        {
            return Result.Conflict(RouteReferences.NameConflictMessage(name));
        }

        Result references = await RouteReferences.CheckExistAsync(
            db,
            command.SourceIds,
            command.TargetIds,
            cancellationToken
        );

        if (!references.IsSuccess)
        {
            return references;
        }

        Route route = Route.Create(name, command.SourceIds, command.TargetIds);

        ValidationResult validation = await validator.ValidateAsync(route, cancellationToken);

        if (!validation.IsValid)
        {
            return Result.Invalid(validation.AsErrors());
        }

        db.Routes.Add(route);
        Result saved = await db.SaveUniquelyNamedAsync(
            ct => NameTakenAsync(name, ct),
            RouteReferences.NameConflictMessage(name),
            cancellationToken
        );

        return saved.IsSuccess ? route.Id : saved;
    }

    private Task<bool> NameTakenAsync(string name, CancellationToken cancellationToken) =>
        db.Routes.AnyAsync(r => r.Name == name, cancellationToken);
}
