using AndRod.Solutions.Application.DataTargets.CreateMqttDataTarget;
using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Domain.DataTargets.Mqtt;
using Ardalis.Result;
using Ardalis.Result.FluentValidation;
using FluentValidation;
using FluentValidation.Results;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Application.DataTargets.UpdateMqttDataTarget;

internal sealed class UpdateMqttDataTargetCommandHandler(IAppDbContext db, IValidator<MqttDataTarget> validator)
    : ICommandHandler<UpdateMqttDataTargetCommand, Result>
{
    public async ValueTask<Result> Handle(UpdateMqttDataTargetCommand command, CancellationToken cancellationToken)
    {
        MqttDataTarget? target = await db
            .DataTargets.OfType<MqttDataTarget>()
            .SingleOrDefaultAsync(t => t.Id == command.Id, cancellationToken);

        if (target is null)
        {
            return Result.NotFound($"MQTT data target '{command.Id}' does not exist.");
        }

        string name = command.Name.Trim();

        if (await NameTakenAsync(name, cancellationToken))
        {
            return Result.Conflict(DataTargetRules.NameConflictMessage(name));
        }

        DataTargetRules.TryParseBrokerUrl(command.BrokerUrl, CreateMqttDataTargetCommandHandler.Schemes, out Uri brokerUrl);
        db.ExpectVersion(target, command.Version);
        target.Rename(name);
        target.Reconfigure(brokerUrl, command.TopicLevels, command.MinimumQuality, command.RejectedTopicLevels);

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
