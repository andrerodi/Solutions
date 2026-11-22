using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.DataTargets.RabbitMq;
using Ardalis.Result;
using FluentValidation;
using Mediator;

namespace AndRod.Solutions.Application.DataTargets.CreateRabbitMqDataTarget;

/// <summary>Creates a data target that publishes to a RabbitMQ exchange.</summary>
/// <param name="BrokerUrl">E.g. <c>amqp://broker:5672/vhost</c>.</param>
/// <param name="Exchange">The exchange; empty for the default exchange.</param>
/// <param name="RoutingKey">The routing key; may contain placeholders such as <c>{path}</c>.</param>
/// <returns>The id of the new data target.</returns>
public sealed record CreateRabbitMqDataTargetCommand(
    string Name,
    string BrokerUrl,
    string? Exchange,
    string RoutingKey
) : ICommand<Result<DataTargetId>>;

internal sealed class CreateRabbitMqDataTargetCommandValidator : AbstractValidator<CreateRabbitMqDataTargetCommand>
{
    public CreateRabbitMqDataTargetCommandValidator()
    {
        RuleFor(x => x.Name).NotEmpty().WithMessage("Name is required.");
        RuleFor(x => x.BrokerUrl)
            .MustBeBrokerUrl(RabbitMqDataTargetConfiguration.UriSchemeAmqp, RabbitMqDataTargetConfiguration.UriSchemeAmqps);
        RuleFor(x => x.RoutingKey).NotEmpty().WithMessage("Routing key is required.");
    }
}
