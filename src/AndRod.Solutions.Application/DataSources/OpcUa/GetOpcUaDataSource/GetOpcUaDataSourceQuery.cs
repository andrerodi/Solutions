using AndRod.Solutions.Domain.DataSources;
using Ardalis.Result;
using Mediator;

namespace AndRod.Solutions.Application.DataSources.OpcUa.GetOpcUaDataSource;

/// <summary>Gets an OPC UA data source to edit it.</summary>
public sealed record GetOpcUaDataSourceQuery(DataSourceId Id) : IQuery<Result<OpcUaDataSourceDetails>>;

/// <summary>An OPC UA data source as edited on the setup page. The password itself is never returned.</summary>
/// <param name="Version">Send it back with the update, so a concurrent edit is detected.</param>
/// <param name="UserName">The user to log in as; empty for anonymous access.</param>
/// <param name="HasPassword">Whether a password is stored; an update without a new password keeps it.</param>
public sealed record OpcUaDataSourceDetails(
    DataSourceId Id,
    long Version,
    string Name,
    string EndpointUrl,
    string SecurityPolicy,
    string UserName,
    bool HasPassword,
    IReadOnlyList<DataSourceVariableDetails> Variables
);

/// <summary>A variable of a data source.</summary>
public sealed record DataSourceVariableDetails(DataSourceVariableId Id, string Path, string Name);
