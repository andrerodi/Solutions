using AndRod.Solutions.Application.DataSources.OpcUa.GetOpcUaDataSource;
using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Domain.DataSources.S7Plus;
using Ardalis.Result;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Application.DataSources.S7Plus.GetS7PlusDataSource;

internal sealed class GetS7PlusDataSourceQueryHandler(IAppDbContext db)
    : IQueryHandler<GetS7PlusDataSourceQuery, Result<S7PlusDataSourceDetails>>
{
    public async ValueTask<Result<S7PlusDataSourceDetails>> Handle(
        GetS7PlusDataSourceQuery query,
        CancellationToken cancellationToken
    )
    {
        S7PlusDataSource? source = await db
            .DataSources.AsNoTracking()
            .OfType<S7PlusDataSource>()
            .SingleOrDefaultAsync(s => s.Id == query.Id, cancellationToken);

        if (source is null)
        {
            return Result.NotFound($"S7 data source '{query.Id}' does not exist.");
        }

        S7PlusDataSourceConfiguration configuration = source.Configuration;

        return new S7PlusDataSourceDetails(
            source.Id,
            source.Version,
            source.Name,
            configuration.Host,
            configuration.SecurityMode,
            configuration.UserName,
            !configuration.Password.IsEmpty,
            configuration.PollInterval,
            configuration.MaxPollInterval,
            [
                .. source
                    .VariableEndpoints.Select(v => new DataSourceVariableDetails(v.Id, v.Path, v.Name))
                    .OrderBy(v => v.Path, StringComparer.Ordinal),
            ]
        );
    }
}
