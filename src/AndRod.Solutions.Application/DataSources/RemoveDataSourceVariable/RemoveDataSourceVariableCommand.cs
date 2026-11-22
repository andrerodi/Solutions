using AndRod.Solutions.Domain.DataSources;
using Ardalis.Result;
using Mediator;

namespace AndRod.Solutions.Application.DataSources.RemoveDataSourceVariable;

/// <summary>Removes a variable from an OPC UA data source.</summary>
public sealed record RemoveDataSourceVariableCommand(DataSourceId Id, DataSourceVariableId VariableId)
    : ICommand<Result>;
