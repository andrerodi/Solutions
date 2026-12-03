using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.DataTargets.Mqtt;
using Ardalis.Result;
using FluentValidation;
using Mediator;

namespace AndRod.Solutions.Application.DataTargets.Mqtt.CreateMqttDataTarget;

internal sealed class CreateMqttDataTargetCommandHandler(IAppDbContext db, IValidator<MqttDataTarget> validator)
    : ICommandHandler<CreateMqttDataTargetCommand, Result<DataTargetId>>
{
    public async ValueTask<Result<DataTargetId>> Handle(
        CreateMqttDataTargetCommand command,
        CancellationToken cancellationToken
    )
    {
        string name = command.Name.Trim();

        return await db.CreateAsync(
            validator,
            name,
            () =>
            {
                DataTargetRules.TryParseBrokerUrl(
                    command.BrokerUrl,
                    MqttDataTargetConfiguration.UriSchemes,
                    out Uri brokerUrl
                );
                MqttDataTargetConfiguration configuration = MqttDataTargetConfiguration.Create(
                    brokerUrl,
                    command.TopicLevels,
                    command.MinimumQuality,
                    command.RejectedTopicLevels
                );

                return MqttDataTarget.Create(name, configuration);
            },
            cancellationToken
        );
    }
}
