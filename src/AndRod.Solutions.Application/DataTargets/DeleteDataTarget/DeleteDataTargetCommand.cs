using AndRod.Solutions.Domain.DataTargets;
using Ardalis.Result;
using Mediator;

namespace AndRod.Solutions.Application.DataTargets.DeleteDataTarget;

/// <summary>Deletes a data target of any kind.</summary>
/// <returns><see cref="ResultStatus.Conflict"/> naming the routes that still send to it.</returns>
public sealed record DeleteDataTargetCommand(DataTargetId Id) : ICommand<Result>;
