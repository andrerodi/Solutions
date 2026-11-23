using AndRod.Solutions.Domain.DataPoints;
using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.DataTargets.Mqtt;
using Ardalis.Result;
using FluentValidation;
using Mediator;

namespace AndRod.Solutions.Application.DataTargets.UpdateMqttDataTarget;

/// <summary>Changes the name, broker, topics and minimum quality of an MQTT data target.</summary>
/// <param name="Version">The version the edit is based on, see <c>MqttDataTargetDetails.Version</c>.</param>
public sealed record UpdateMqttDataTargetCommand(
    DataTargetId Id,
    long Version,
    string Name,
    string BrokerUrl,
    IReadOnlyList<MqttTopicLevel> TopicLevels,
    DataQuality MinimumQuality = DataQuality.Good,
    IReadOnlyList<MqttTopicLevel>? RejectedTopicLevels = null
) : ICommand<Result>;

internal sealed class UpdateMqttDataTargetCommandValidator : AbstractValidator<UpdateMqttDataTargetCommand>
{
    public UpdateMqttDataTargetCommandValidator()
    {
        RuleFor(x => x.Name).NotEmpty().WithMessage("Name is required.");
        RuleFor(x => x.BrokerUrl)
            .MustBeBrokerUrl(MqttDataTargetConfiguration.UriSchemeMqtt, MqttDataTargetConfiguration.UriSchemeMqtts);
        RuleFor(x => x.TopicLevels).NotNull().WithMessage("Topic must have at least one level.");
        RuleFor(x => x.MinimumQuality).IsInEnum().WithMessage("Minimum quality '{PropertyValue}' is unknown.");
    }
}
