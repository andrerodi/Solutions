using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Domain.Routes;
using Ardalis.Result;
using Ardalis.Result.FluentValidation;
using FluentValidation;
using FluentValidation.Results;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Application.Routes.UpdateRoute;

internal sealed class UpdateRouteCommandHandler(IAppDbContext db, IValidator<Route> validator)
    : ICommandHandler<UpdateRouteCommand, Result>
{
    public async ValueTask<Result> Handle(UpdateRouteCommand command, CancellationToken cancellationToken)
    {
        Route? route = await db.Routes.SingleOrDefaultAsync(r => r.Id == command.Id, cancellationToken);

        if (route is null)
        {
            return Result.NotFound($"Route '{command.Id}' does not exist.");
        }

        string name = command.Name.Trim();

        if (await NameTakenAsync(name, cancellationToken))
        {
            return Result.Conflict(RouteReferences.NameConflictMessage(name));
        }

        Result references = await RouteReferences.CheckExistAsync(
            db,
            command.SourceId,
            command.TargetIds,
            cancellationToken
        );

        if (!references.IsSuccess)
        {
            return references;
        }

        db.ExpectVersion(route, command.Version);
        route.Rename(name);
        route.ChangeSource(command.SourceId);
        route.SetTargets(command.TargetIds);

        ValidationResult validation = await validator.ValidateAsync(route, cancellationToken);

        if (!validation.IsValid)
        {
            return Result.Invalid(validation.AsErrors());
        }

        return await db.SaveUniquelyNamedAsync(
            ct => NameTakenAsync(name, ct),
            RouteReferences.NameConflictMessage(name),
            cancellationToken
        );

        Task<bool> NameTakenAsync(string candidate, CancellationToken ct) =>
            db.Routes.AnyAsync(r => r.Name == candidate && r.Id != command.Id, ct);
    }
}
