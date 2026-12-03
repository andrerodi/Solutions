using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Domain.DataSources.S7Plus;
using Ardalis.Result;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Application.DataSources.S7Plus.GetS7PlusDataSourceConnection;

internal sealed class GetS7PlusDataSourceConnectionQueryHandler(IAppDbContext db)
    : IQueryHandler<GetS7PlusDataSourceConnectionQuery, Result<S7PlusDataSourceConfiguration>>
{
    public async ValueTask<Result<S7PlusDataSourceConfiguration>> Handle(
        GetS7PlusDataSourceConnectionQuery query,
        CancellationToken cancellationToken
    )
    {
        S7PlusDataSource? source = await db
            .DataSources.AsNoTracking()
            .OfType<S7PlusDataSource>()
            .SingleOrDefaultAsync(s => s.Id == query.Id, cancellationToken);

        return source is null
            ? Result.NotFound($"S7comm-Plus data source '{query.Id}' does not exist.")
            : source.Configuration;
    }
}
