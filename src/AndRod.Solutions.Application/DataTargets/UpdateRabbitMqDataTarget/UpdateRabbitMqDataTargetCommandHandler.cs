using AndRod.Solutions.Application.DataTargets.CreateRabbitMqDataTarget;
using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Domain.DataTargets.RabbitMq;
using Ardalis.Result;
using Ardalis.Result.FluentValidation;
using FluentValidation;
using FluentValidation.Results;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Application.DataTargets.UpdateRabbitMqDataTarget;

internal sealed class UpdateRabbitMqDataTargetCommandHandler(
    IAppDbContext db,
    IValidator<RabbitMqDataTarget> validator
) : ICommandHandler<UpdateRabbitMqDataTargetCommand, Result>
{
    public async ValueTask<Result> Handle(
        UpdateRabbitMqDataTargetCommand command,
        CancellationToken cancellationToken
    )
    {
        RabbitMqDataTarget? target = await db
            .DataTargets.OfType<RabbitMqDataTarget>()
            .SingleOrDefaultAsync(t => t.Id == command.Id, cancellationToken);

        if (target is null)
        {
            return Result.NotFound($"RabbitMQ data target '{command.Id}' does not exist.");
        }

        string name = command.Name.Trim();

        if (await NameTakenAsync(name, cancellationToken))
        {
            return Result.Conflict(DataTargetRules.NameConflictMessage(name));
        }

        DataTargetRules.TryParseBrokerUrl(command.BrokerUrl, CreateRabbitMqDataTargetCommandHandler.Schemes, out Uri brokerUrl);
        db.ExpectVersion(target, command.Version);
        target.Rename(name);
        target.Reconfigure(
            brokerUrl,
            command.Exchange?.Trim() ?? RabbitMqDataTargetConfiguration.DefaultExchange,
            command.RoutingKey.Trim()
        );

        ValidationResult validation = await validator.ValidateAsync(target, cancellationToken);

        if (!validation.IsValid)
        {
            return Result.Invalid(validation.AsErrors());
        }

        return await db.SaveUniquelyNamedAsync(
            ct => NameTakenAsync(name, ct),
            DataTargetRules.NameConflictMessage(name),
            cancellationToken
        );

        Task<bool> NameTakenAsync(string candidate, CancellationToken ct) =>
            db.DataTargets.AnyAsync(t => t.Name == candidate && t.Id != command.Id, ct);
    }
}
