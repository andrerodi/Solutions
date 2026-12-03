using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using Ardalis.Result;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Application.DataSources.OpcUa.GetOpcUaDataSource;

internal sealed class GetOpcUaDataSourceQueryHandler(IAppDbContext db)
    : IQueryHandler<GetOpcUaDataSourceQuery, Result<OpcUaDataSourceDetails>>
{
    public async ValueTask<Result<OpcUaDataSourceDetails>> Handle(
        GetOpcUaDataSourceQuery query,
        CancellationToken cancellationToken
    )
    {
        OpcUaDataSource? source = await db
            .DataSources.AsNoTracking()
            .OfType<OpcUaDataSource>()
            .SingleOrDefaultAsync(s => s.Id == query.Id, cancellationToken);

        if (source is null)
        {
            return Result.NotFound($"OPC UA data source '{query.Id}' does not exist.");
        }

        OpcUaDataSourceConfiguration configuration = source.Configuration;
        bool anonymous = configuration.Password.IsEmpty;

        return new OpcUaDataSourceDetails(
            source.Id,
            source.Version,
            source.Name,
            configuration.EndpointUrl.ToString(),
            configuration.SecurityPolicy,
            anonymous ? "" : configuration.UserName,
            !anonymous,
            [
                .. source
                    .VariableEndpoints.Select(v => new DataSourceVariableDetails(v.Id, v.Path, v.Name))
                    .OrderBy(v => v.Path, StringComparer.Ordinal),
            ]
        );
    }
}
