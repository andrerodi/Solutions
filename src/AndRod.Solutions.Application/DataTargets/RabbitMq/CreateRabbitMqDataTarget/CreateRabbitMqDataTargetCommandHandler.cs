using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.DataTargets.RabbitMq;
using Ardalis.Result;
using FluentValidation;
using Mediator;

namespace AndRod.Solutions.Application.DataTargets.RabbitMq.CreateRabbitMqDataTarget;

internal sealed class CreateRabbitMqDataTargetCommandHandler(IAppDbContext db, IValidator<RabbitMqDataTarget> validator)
    : ICommandHandler<CreateRabbitMqDataTargetCommand, Result<DataTargetId>>
{
    public async ValueTask<Result<DataTargetId>> Handle(
        CreateRabbitMqDataTargetCommand command,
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
                    RabbitMqDataTargetConfiguration.UriSchemes,
                    out Uri brokerUrl
                );
                RabbitMqDataTargetConfiguration configuration = RabbitMqDataTargetConfiguration.Create(
                    brokerUrl,
                    command.Exchange?.Trim() ?? RabbitMqDataTargetConfiguration.DefaultExchange,
                    command.RoutingKey.Trim()
                );

                return RabbitMqDataTarget.Create(name, configuration);
            },
            cancellationToken
        );
    }
}
