using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Domain.DataTargets;
using Ardalis.Result;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Application.DataTargets.DeleteDataTarget;

internal sealed class DeleteDataTargetCommandHandler(IAppDbContext db)
    : ICommandHandler<DeleteDataTargetCommand, Result>
{
    public async ValueTask<Result> Handle(DeleteDataTargetCommand command, CancellationToken cancellationToken)
    {
        DataTarget? target = await db.DataTargets.SingleOrDefaultAsync(
            t => t.Id == command.Id,
            cancellationToken
        );

        if (target is null)
        {
            return Result.NotFound($"Data target '{command.Id}' does not exist.");
        }

        List<string> routes = await RouteNamesAsync(cancellationToken);

        if (routes.Count > 0)
        {
            return Result.Conflict(InUse(target.Name, routes));
        }

        db.DataTargets.Remove(target);

        return await db.DeleteUnreferencedAsync(RouteNamesAsync, r => InUse(target.Name, r), cancellationToken);

        Task<List<string>> RouteNamesAsync(CancellationToken ct) =>
            db.Routes.Where(r => r.Targets.Any(t => t.TargetId == command.Id)).Select(r => r.Name).ToListAsync(ct);
    }

    private static string InUse(string name, IReadOnlyCollection<string> routes) =>
        $"Data target '{name}' is used by {(routes.Count == 1 ? "route" : "routes")} "
        + $"{string.Join(", ", routes.Order().Select(r => $"'{r}'"))}. Change or delete {(routes.Count == 1 ? "it" : "them")} first.";
}
