using AndRod.Solutions.Domain.DataTargets;
using Ardalis.Result;
using Mediator;

namespace AndRod.Solutions.Application.DataTargets.RabbitMq.GetRabbitMqDataTarget;

/// <summary>Gets a RabbitMQ data target to edit it.</summary>
public sealed record GetRabbitMqDataTargetQuery(DataTargetId Id) : IQuery<Result<RabbitMqDataTargetDetails>>;

/// <summary>A RabbitMQ data target as edited on the setup page.</summary>
/// <param name="Version">Send it back with the update, so a concurrent edit is detected.</param>
public sealed record RabbitMqDataTargetDetails(
    DataTargetId Id,
    long Version,
    string Name,
    string BrokerUrl,
    string Exchange,
    string RoutingKey
);
