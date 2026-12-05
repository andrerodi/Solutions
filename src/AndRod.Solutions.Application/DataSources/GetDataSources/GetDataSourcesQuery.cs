using AndRod.Solutions.Domain.DataSources;
using Mediator;

namespace AndRod.Solutions.Application.DataSources.GetDataSources;

/// <summary>Lists all data sources for the node board, ordered by name.</summary>
public sealed record GetDataSourcesQuery : IQuery<IReadOnlyList<DataSourceSummary>>;

/// <summary>A data source as listed on the node board.</summary>
/// <param name="Kind">The protocol, one of <see cref="DataSourceKinds"/>.</param>
/// <param name="Endpoint">Where it connects to, e.g. <c>opc.tcp://plc:4840</c>.</param>
/// <param name="RouteNames">The routes that read from it; it cannot be deleted while there are any.</param>
public sealed record DataSourceSummary(
    DataSourceId Id,
    string Name,
    string Kind,
    string Endpoint,
    int VariableCount,
    IReadOnlyList<string> RouteNames
);

/// <summary>The values of <see cref="DataSourceSummary.Kind"/>.</summary>
public static class DataSourceKinds
{
    public const string OPC_UA = "OPC UA";
    public const string S7_PLUS = "S7comm-Plus";
}
