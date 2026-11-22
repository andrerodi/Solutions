using AndRod.Solutions.Domain.DataSources;
using Ardalis.Result;
using Mediator;

namespace AndRod.Solutions.Application.DataSources.DeleteDataSource;

/// <summary>Deletes a data source with its variables.</summary>
/// <returns><see cref="ResultStatus.Conflict"/> naming the routes that still read from it.</returns>
public sealed record DeleteDataSourceCommand(DataSourceId Id) : ICommand<Result>;
