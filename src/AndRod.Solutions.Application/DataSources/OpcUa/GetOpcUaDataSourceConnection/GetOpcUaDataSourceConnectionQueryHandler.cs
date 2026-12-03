using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using Ardalis.Result;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Application.DataSources.OpcUa.GetOpcUaDataSourceConnection;

internal sealed class GetOpcUaDataSourceConnectionQueryHandler(IAppDbContext db)
    : IQueryHandler<GetOpcUaDataSourceConnectionQuery, Result<OpcUaDataSourceConfiguration>>
{
    public async ValueTask<Result<OpcUaDataSourceConfiguration>> Handle(
        GetOpcUaDataSourceConnectionQuery query,
        CancellationToken cancellationToken
    )
    {
        OpcUaDataSource? source = await db
            .DataSources.AsNoTracking()
            .OfType<OpcUaDataSource>()
            .SingleOrDefaultAsync(s => s.Id == query.Id, cancellationToken);

        return source is null
            ? Result.NotFound($"OPC UA data source '{query.Id}' does not exist.")
            : source.Configuration;
    }
}
