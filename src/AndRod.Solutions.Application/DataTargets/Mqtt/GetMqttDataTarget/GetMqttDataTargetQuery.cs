using AndRod.Solutions.Domain.DataPoints;
using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.DataTargets.Mqtt;
using Ardalis.Result;
using Mediator;

namespace AndRod.Solutions.Application.DataTargets.Mqtt.GetMqttDataTarget;

/// <summary>Gets an MQTT data target to edit it.</summary>
public sealed record GetMqttDataTargetQuery(DataTargetId Id) : IQuery<Result<MqttDataTargetDetails>>;

/// <summary>An MQTT data target as edited on the setup page.</summary>
/// <param name="Version">Send it back with the update, so a concurrent edit is detected.</param>
public sealed record MqttDataTargetDetails(
    DataTargetId Id,
    long Version,
    string Name,
    string BrokerUrl,
    IReadOnlyList<MqttTopicLevel> TopicLevels,
    DataQuality MinimumQuality,
    IReadOnlyList<MqttTopicLevel> RejectedTopicLevels
);
