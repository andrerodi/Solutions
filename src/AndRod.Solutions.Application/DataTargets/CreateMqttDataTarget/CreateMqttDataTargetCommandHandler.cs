using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.DataTargets.Mqtt;
using Ardalis.Result;
using Ardalis.Result.FluentValidation;
using FluentValidation;
using FluentValidation.Results;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Application.DataTargets.CreateMqttDataTarget;

internal sealed class CreateMqttDataTargetCommandHandler(IAppDbContext db, IValidator<MqttDataTarget> validator)
    : ICommandHandler<CreateMqttDataTargetCommand, Result<DataTargetId>>
{
    internal static readonly string[] Schemes =
    [
        MqttDataTargetConfiguration.UriSchemeMqtt,
        MqttDataTargetConfiguration.UriSchemeMqtts,
    ];

    public async ValueTask<Result<DataTargetId>> Handle(
        CreateMqttDataTargetCommand command,
        CancellationToken cancellationToken
    )
    {
        string name = command.Name.Trim();

        if (await NameTakenAsync(name, cancellationToken))
        {
            return Result.Conflict(DataTargetRules.NameConflictMessage(name));
        }

        DataTargetRules.TryParseBrokerUrl(command.BrokerUrl, Schemes, out Uri brokerUrl);
        MqttDataTarget target = MqttDataTarget.Create(
            name,
            MqttDataTargetConfiguration.Create(
                brokerUrl,
                command.TopicLevels,
                command.MinimumQuality,
                command.RejectedTopicLevels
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
