using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.DataTargets.RabbitMq;
using Ardalis.Result;
using FluentValidation;
using Mediator;

namespace AndRod.Solutions.Application.DataTargets.UpdateRabbitMqDataTarget;

/// <summary>Changes the name, broker and routing of a RabbitMQ data target.</summary>
/// <param name="Version">The version the edit is based on, see <c>RabbitMqDataTargetDetails.Version</c>.</param>
public sealed record UpdateRabbitMqDataTargetCommand(
    DataTargetId Id,
    long Version,
    string Name,
    string BrokerUrl,
    string? Exchange,
    string RoutingKey
) : ICommand<Result>;

internal sealed class UpdateRabbitMqDataTargetCommandValidator : AbstractValidator<UpdateRabbitMqDataTargetCommand>
{
    public UpdateRabbitMqDataTargetCommandValidator()
    {
        RuleFor(x => x.Name).NotEmpty().WithMessage("Name is required.");
        RuleFor(x => x.BrokerUrl)
            .MustBeBrokerUrl(RabbitMqDataTargetConfiguration.UriSchemeAmqp, RabbitMqDataTargetConfiguration.UriSchemeAmqps);
        RuleFor(x => x.RoutingKey).NotEmpty().WithMessage("Routing key is required.");
    }
}
