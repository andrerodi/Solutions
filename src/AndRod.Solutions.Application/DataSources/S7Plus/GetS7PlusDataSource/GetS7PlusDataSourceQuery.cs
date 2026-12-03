using AndRod.Solutions.Application.DataSources.OpcUa.GetOpcUaDataSource;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.S7Plus;
using Ardalis.Result;
using Mediator;

namespace AndRod.Solutions.Application.DataSources.S7Plus.GetS7PlusDataSource;

/// <summary>Gets an S7comm-Plus data source to edit it.</summary>
public sealed record GetS7PlusDataSourceQuery(DataSourceId Id) : IQuery<Result<S7PlusDataSourceDetails>>;

/// <summary>An S7comm-Plus data source as edited on the setup page. The password itself is never returned.</summary>
/// <param name="Version">Send it back with the update, so a concurrent edit is detected.</param>
/// <param name="UserName">The user to log in as; empty for none.</param>
/// <param name="HasPassword">Whether a password is stored; an update without a new password keeps it.</param>
public sealed record S7PlusDataSourceDetails(
    DataSourceId Id,
    long Version,
    string Name,
    string Host,
    S7PlusSecurityMode SecurityMode,
    string UserName,
    bool HasPassword,
    TimeSpan PollInterval,
    TimeSpan MaxPollInterval,
    IReadOnlyList<DataSourceVariableDetails> Variables
);
