using AndRod.Solutions.Domain.DataPoints;
using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.DataTargets.Mqtt;
using Ardalis.Result;
using FluentValidation;
using Mediator;

namespace AndRod.Solutions.Application.DataTargets.CreateMqttDataTarget;

/// <summary>Creates a data target that publishes to an MQTT broker.</summary>
/// <param name="BrokerUrl">E.g. <c>mqtt://broker:1883</c> or <c>mqtts://broker:8883</c>.</param>
/// <param name="TopicLevels">The levels of the topic, in order.</param>
/// <param name="MinimumQuality">The worst quality published to <paramref name="TopicLevels"/>.</param>
/// <param name="RejectedTopicLevels">Where worse values are published; <c>null</c> or empty to drop them.</param>
/// <returns>The id of the new data target.</returns>
public sealed record CreateMqttDataTargetCommand(
    string Name,
    string BrokerUrl,
    IReadOnlyList<MqttTopicLevel> TopicLevels,
    DataQuality MinimumQuality = DataQuality.Good,
    IReadOnlyList<MqttTopicLevel>? RejectedTopicLevels = null
) : ICommand<Result<DataTargetId>>;

internal sealed class CreateMqttDataTargetCommandValidator : AbstractValidator<CreateMqttDataTargetCommand>
{
    public CreateMqttDataTargetCommandValidator()
    {
        RuleFor(x => x.Name).NotEmpty().WithMessage("Name is required.");
        RuleFor(x => x.BrokerUrl)
            .MustBeBrokerUrl(MqttDataTargetConfiguration.UriSchemeMqtt, MqttDataTargetConfiguration.UriSchemeMqtts);
        RuleFor(x => x.TopicLevels).NotNull().WithMessage("Topic must have at least one level.");
        RuleFor(x => x.MinimumQuality).IsInEnum().WithMessage("Minimum quality '{PropertyValue}' is unknown.");
    }
}
