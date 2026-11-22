using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Domain.Routes;
using Ardalis.Result;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Application.Routes.DeleteRoute;

internal sealed class DeleteRouteCommandHandler(IAppDbContext db) : ICommandHandler<DeleteRouteCommand, Result>
{
    public async ValueTask<Result> Handle(DeleteRouteCommand command, CancellationToken cancellationToken)
    {
        Route? route = await db.Routes.SingleOrDefaultAsync(r => r.Id == command.Id, cancellationToken);

        if (route is null)
        {
            return Result.NotFound($"Route '{command.Id}' does not exist.");
        }

        db.Routes.Remove(route);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return Result.Success();
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Conflict(SaveChangesExtensions.CHANGED_CONCURRENTLY);
        }
    }
}
