using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Domain.DataTargets.RabbitMq;
using Ardalis.Result;
using FluentValidation;
using Mediator;

namespace AndRod.Solutions.Application.DataTargets.RabbitMq.UpdateRabbitMqDataTarget;

internal sealed class UpdateRabbitMqDataTargetCommandHandler(IAppDbContext db, IValidator<RabbitMqDataTarget> validator)
    : ICommandHandler<UpdateRabbitMqDataTargetCommand, Result>
{
    public async ValueTask<Result> Handle(
        UpdateRabbitMqDataTargetCommand command,
        CancellationToken cancellationToken
    ) =>
        await db.UpdateAsync(
            validator,
            command.Id,
            command.Version,
            "RabbitMQ",
            command.Name.Trim(),
            (RabbitMqDataTarget target) =>
            {
                DataTargetRules.TryParseBrokerUrl(
                    command.BrokerUrl,
                    RabbitMqDataTargetConfiguration.UriSchemes,
                    out Uri brokerUrl
                );
                target.Reconfigure(
                    brokerUrl,
                    command.Exchange?.Trim() ?? RabbitMqDataTargetConfiguration.DefaultExchange,
                    command.RoutingKey.Trim()
                );
            },
            cancellationToken
        );
}
