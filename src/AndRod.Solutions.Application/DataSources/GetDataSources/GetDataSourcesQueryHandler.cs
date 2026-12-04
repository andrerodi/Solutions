using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Domain.DataSources.S7Plus;
using AndRod.Solutions.Domain.Routes;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Application.DataSources.GetDataSources;

internal sealed class GetDataSourcesQueryHandler(IAppDbContext db)
    : IQueryHandler<GetDataSourcesQuery, IReadOnlyList<DataSourceSummary>>
{
    public async ValueTask<IReadOnlyList<DataSourceSummary>> Handle(
        GetDataSourcesQuery query,
        CancellationToken cancellationToken
    )
    {
        // Few rows: loaded whole and mapped in memory, so the per-protocol configuration needs no SQL casts.
        List<DataSource> sources = await db.DataSources.AsNoTracking().ToListAsync(cancellationToken);
        // Mapped in memory too: SelectMany over the auto-included sources needs APPLY, which SQLite lacks.
        List<Route> routes = await db.Routes.AsNoTracking().ToListAsync(cancellationToken);
        ILookup<DataSourceId, string> routeNames = routes
            .SelectMany(r => r.Sources.Select(s => (s.SourceId, RouteName: r.Name)))
            .ToLookup(r => r.SourceId, r => r.RouteName);

        return
        [
            .. sources
                .Select(source => new DataSourceSummary(
                    source.Id,
                    source.Name,
                    Kind(source),
                    Endpoint(source),
                    source.VariableEndpoints.Count,
                    [.. routeNames[source.Id].Order(StringComparer.OrdinalIgnoreCase)]
                ))
                .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase),
        ];
    }

    private static string Kind(DataSource source) =>
        source switch
        {
            OpcUaDataSource => DataSourceKinds.OPC_UA,
            S7PlusDataSource => DataSourceKinds.S7_PLUS,
            _ => source.GetType().Name,
        };

    private static string Endpoint(DataSource source) =>
        source switch
        {
            OpcUaDataSource opcUa => opcUa.Configuration.EndpointUrl.ToString(),
            S7PlusDataSource s7 => s7.Configuration.Host,
            _ => "",
        };
}
