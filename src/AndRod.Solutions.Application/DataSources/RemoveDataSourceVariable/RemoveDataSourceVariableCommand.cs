using AndRod.Solutions.Domain.DataSources;
using Ardalis.Result;
using Mediator;

namespace AndRod.Solutions.Application.DataSources.RemoveDataSourceVariable;

/// <summary>Removes a variable from a data source (OPC UA or S7comm-Plus).</summary>
public sealed record RemoveDataSourceVariableCommand(DataSourceId Id, DataSourceVariableId VariableId)
    : ICommand<Result>;
