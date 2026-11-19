using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Domain.DataTargets;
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

        if (!await db.DataSources.AnyAsync(s => s.Id == command.SourceId, cancellationToken))
        {
            return Result.NotFound($"Data source '{command.SourceId}' does not exist.");
        }

        DataTargetId[] targetIds = [.. command.TargetIds.Distinct()];

        List<DataTargetId> existingTargetIds = await db
            .DataTargets.Where(t => targetIds.Contains(t.Id))
            .Select(t => t.Id)
            .ToListAsync(cancellationToken);

        DataTargetId[] missingTargetIds = [.. targetIds.Except(existingTargetIds)];

        if (missingTargetIds.Length > 0)
        {
            return Result.NotFound(
                [.. missingTargetIds.Select(id => $"Data target '{id}' does not exist.")]
            );
        }

        Route route = Route.Create(command.Name, command.SourceId, targetIds);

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
        Result.Conflict($"A route named '{name}' already exists.");
}
