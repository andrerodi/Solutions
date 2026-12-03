using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Domain.DataTargets.Mqtt;
using Ardalis.Result;
using FluentValidation;
using Mediator;

namespace AndRod.Solutions.Application.DataTargets.Mqtt.UpdateMqttDataTarget;

internal sealed class UpdateMqttDataTargetCommandHandler(IAppDbContext db, IValidator<MqttDataTarget> validator)
    : ICommandHandler<UpdateMqttDataTargetCommand, Result>
{
    public async ValueTask<Result> Handle(UpdateMqttDataTargetCommand command, CancellationToken cancellationToken) =>
        await db.UpdateAsync(
            validator,
            command.Id,
            command.Version,
            "MQTT",
            command.Name.Trim(),
            (MqttDataTarget target) =>
            {
                DataTargetRules.TryParseBrokerUrl(
                    command.BrokerUrl,
                    MqttDataTargetConfiguration.UriSchemes,
                    out Uri brokerUrl
                );
                target.Reconfigure(brokerUrl, command.TopicLevels, command.MinimumQuality, command.RejectedTopicLevels);
            },
            cancellationToken
        );
}
