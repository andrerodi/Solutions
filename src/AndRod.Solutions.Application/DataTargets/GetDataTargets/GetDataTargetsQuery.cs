using AndRod.Solutions.Domain.DataTargets;
using Mediator;

namespace AndRod.Solutions.Application.DataTargets.GetDataTargets;

/// <summary>Lists all data targets for the node board, ordered by name.</summary>
public sealed record GetDataTargetsQuery : IQuery<IReadOnlyList<DataTargetSummary>>;

/// <summary>What protocol a data target publishes with.</summary>
public enum DataTargetKind
{
    Mqtt,
    RabbitMq,
}

/// <summary>A data target as listed on the node board.</summary>
/// <param name="Broker">Where it publishes to, e.g. <c>mqtt://broker:1883</c>.</param>
/// <param name="Destination">The topic, or exchange and routing key, e.g. <c>plant/{sourceId}/{path}</c>.</param>
/// <param name="RouteNames">The routes that send to it; it cannot be deleted while there are any.</param>
public sealed record DataTargetSummary(
    DataTargetId Id,
    string Name,
    DataTargetKind Kind,
    string Broker,
    string Destination,
    IReadOnlyList<string> RouteNames
);
