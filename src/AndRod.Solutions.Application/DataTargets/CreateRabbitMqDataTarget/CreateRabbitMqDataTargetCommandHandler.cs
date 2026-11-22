using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.DataTargets.RabbitMq;
using Ardalis.Result;
using Ardalis.Result.FluentValidation;
using FluentValidation;
using FluentValidation.Results;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Application.DataTargets.CreateRabbitMqDataTarget;

internal sealed class CreateRabbitMqDataTargetCommandHandler(
    IAppDbContext db,
    IValidator<RabbitMqDataTarget> validator
) : ICommandHandler<CreateRabbitMqDataTargetCommand, Result<DataTargetId>>
{
    internal static readonly string[] Schemes =
    [
        RabbitMqDataTargetConfiguration.UriSchemeAmqp,
        RabbitMqDataTargetConfiguration.UriSchemeAmqps,
    ];

    public async ValueTask<Result<DataTargetId>> Handle(
        CreateRabbitMqDataTargetCommand command,
        CancellationToken cancellationToken
    )
    {
        string name = command.Name.Trim();

        if (await NameTakenAsync(name, cancellationToken))
        {
            return Result.Conflict(DataTargetRules.NameConflictMessage(name));
        }

        DataTargetRules.TryParseBrokerUrl(command.BrokerUrl, Schemes, out Uri brokerUrl);
        RabbitMqDataTarget target = RabbitMqDataTarget.Create(
            name,
            RabbitMqDataTargetConfiguration.Create(
                brokerUrl,
                command.Exchange?.Trim() ?? RabbitMqDataTargetConfiguration.DefaultExchange,
                command.RoutingKey.Trim()
            )
        );

        ValidationResult validation = await validator.ValidateAsync(target, cancellationToken);

        if (!validation.IsValid)
        {
            return Result.Invalid(validation.AsErrors());
        }

        db.DataTargets.Add(target);
        Result saved = await db.SaveUniquelyNamedAsync(
            ct => NameTakenAsync(name, ct),
            DataTargetRules.NameConflictMessage(name),
            cancellationToken
        );

        return saved.IsSuccess ? target.Id : Result.Conflict([.. saved.Errors]);
    }

    private Task<bool> NameTakenAsync(string name, CancellationToken cancellationToken) =>
        db.DataTargets.AnyAsync(t => t.Name == name, cancellationToken);
}
