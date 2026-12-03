using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using Ardalis.Result;
using Mediator;

namespace AndRod.Solutions.Application.DataSources.OpcUa.GetOpcUaDataSourceConnection;

/// <summary>
/// Gets the connection settings of an OPC UA data source, to connect to its server, e.g. to browse it.
/// </summary>
/// <remarks>The result includes the password: use it to connect only, never send it to a client.</remarks>
public sealed record GetOpcUaDataSourceConnectionQuery(DataSourceId Id) : IQuery<Result<OpcUaDataSourceConfiguration>>;
