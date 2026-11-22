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
        DataSource? source = await db.DataSources.SingleOrDefaultAsync(
            s => s.Id == command.Id,
            cancellationToken
        );

        if (source is null)
        {
            return Result.NotFound($"Data source '{command.Id}' does not exist.");
        }

        List<string> routes = await RouteNamesAsync(cancellationToken);

        if (routes.Count > 0)
        {
            return Result.Conflict(InUse(source.Name, routes));
        }

        db.DataSources.Remove(source);

        return await db.DeleteUnreferencedAsync(RouteNamesAsync, r => InUse(source.Name, r), cancellationToken);

        Task<List<string>> RouteNamesAsync(CancellationToken ct) =>
            db.Routes.Where(r => r.SourceId == command.Id).Select(r => r.Name).ToListAsync(ct);
    }

    private static string InUse(string name, IReadOnlyCollection<string> routes) =>
        $"Data source '{name}' is used by {(routes.Count == 1 ? "route" : "routes")} "
        + $"{string.Join(", ", routes.Order().Select(r => $"'{r}'"))}. Change or delete {(routes.Count == 1 ? "it" : "them")} first.";
}
