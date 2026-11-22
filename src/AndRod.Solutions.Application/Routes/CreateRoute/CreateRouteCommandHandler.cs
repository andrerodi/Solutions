using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Domain.Routes;
using Ardalis.Result;
using Ardalis.Result.FluentValidation;
using FluentValidation;
using FluentValidation.Results;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Application.Routes.CreateRoute;

internal sealed class CreateRouteCommandHandler(IAppDbContext db, IValidator<Route> routeValidator)
    : ICommandHandler<CreateRouteCommand, Result<RouteId>>
{
    public async ValueTask<Result<RouteId>> Handle(
        CreateRouteCommand command,
        CancellationToken cancellationToken
    )
    {
        if (await NameExistsAsync(command.Name, cancellationToken))
        {
            return NameConflict(command.Name);
        }

        Result references = await RouteReferences.CheckExistAsync(
            db,
            command.SourceId,
            command.TargetIds,
            cancellationToken
        );

        if (!references.IsSuccess)
        {
            return Result.NotFound([.. references.Errors]);
        }

        Route route = Route.Create(command.Name, command.SourceId, command.TargetIds);

        ValidationResult validation = await routeValidator.ValidateAsync(route, cancellationToken);

        if (!validation.IsValid)
        {
            return Result.Invalid(validation.AsErrors());
        }

        db.Routes.Add(route);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // A concurrent request may have created a route with the same name between the check above and
            // the insert, so the unique index rejected ours. Checked again rather than by provider error code.
            if (await NameExistsAsync(command.Name, CancellationToken.None))
            {
                return NameConflict(command.Name);
            }

            throw;
        }

        return Result.Success(route.Id);
    }

    private Task<bool> NameExistsAsync(string name, CancellationToken cancellationToken) =>
        db.Routes.AnyAsync(r => r.Name == name, cancellationToken);

    private static Result<RouteId> NameConflict(string name) =>
        Result.Conflict(RouteReferences.NameConflictMessage(name));
}
