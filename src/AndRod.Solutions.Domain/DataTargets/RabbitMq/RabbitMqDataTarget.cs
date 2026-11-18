using FluentValidation;

namespace AndRod.Solutions.Domain.DataTargets.RabbitMq;

/// <summary>
/// A data target that publishes messages to a RabbitMQ exchange.
/// </summary>
public sealed class RabbitMqDataTarget : DataTarget
{
    private RabbitMqDataTarget() { } // EF

    private RabbitMqDataTarget(string name, RabbitMqDataTargetConfiguration configuration)
        : base(name, configuration) { }

    /// <summary>
    /// Gets the configuration specific to the RabbitMQ data target.
    /// </summary>
    public new RabbitMqDataTargetConfiguration Configuration =>
        (RabbitMqDataTargetConfiguration)base.Configuration;

    /// <summary>
    /// Creates a new <see cref="RabbitMqDataTarget"/> with the specified name and configuration.
    /// </summary>
    public static RabbitMqDataTarget Create(
        string name,
        RabbitMqDataTargetConfiguration configuration
    )
    {
        return new RabbitMqDataTarget(name, configuration);
    }
}

internal sealed class RabbitMqDataTargetValidator : AbstractValidator<RabbitMqDataTarget>
{
    public RabbitMqDataTargetValidator(
        IValidator<DataTarget> dataTargetValidator,
        IValidator<RabbitMqDataTargetConfiguration> configurationValidator
    )
    {
        Include(dataTargetValidator);

        RuleFor(x => x.Configuration)
            .NotNull()
            .WithMessage("RabbitMqDataTarget configuration must not be null.")
            .SetValidator(configurationValidator);
    }
}
