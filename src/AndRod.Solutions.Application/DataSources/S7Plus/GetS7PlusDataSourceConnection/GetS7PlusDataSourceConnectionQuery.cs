using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.S7Plus;
using Ardalis.Result;
using Mediator;

namespace AndRod.Solutions.Application.DataSources.S7Plus.GetS7PlusDataSourceConnection;

/// <summary>
/// Gets the connection settings of an S7comm-Plus data source, to connect to its PLC, e.g. to browse it.
/// </summary>
/// <remarks>The result includes the password: use it to connect only, never send it to a client.</remarks>
public sealed record GetS7PlusDataSourceConnectionQuery(DataSourceId Id)
    : IQuery<Result<S7PlusDataSourceConfiguration>>;
