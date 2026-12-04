using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Domain.DataSources;
using Ardalis.Result;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Application.DataSources.DeleteDataSource;

internal sealed class DeleteDataSourceCommandHandler(IAppDbContext db)
    : ICommandHandler<DeleteDataSourceCommand, Result>
{
    public async ValueTask<Result> Handle(DeleteDataSourceCommand command, CancellationToken cancellationToken)
    {
        DataSource? source = await db.DataSources.SingleOrDefaultAsync(s => s.Id == command.Id, cancellationToken);

        if (source is null)
        {
            return Result.NotFound($"Data source '{command.Id}' does not exist.");
        }

        return await db.DeleteUnusedAsync(
            "Data source",
            source.Name,
            () => db.DataSources.Remove(source),
            ct => db.Routes.Where(r => r.Sources.Any(s => s.SourceId == command.Id)).Select(r => r.Name).ToListAsync(ct),
            cancellationToken
        );
    }
}
