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
        DataTarget? target = await db.DataTargets.SingleOrDefaultAsync(t => t.Id == command.Id, cancellationToken);

        if (target is null)
        {
            return Result.NotFound($"Data target '{command.Id}' does not exist.");
        }

        return await db.DeleteUnusedAsync(
            "Data target",
            target.Name,
            () => db.DataTargets.Remove(target),
            ct =>
                db.Routes.Where(r => r.Targets.Any(t => t.TargetId == command.Id)).Select(r => r.Name).ToListAsync(ct),
            cancellationToken
        );
    }
}
