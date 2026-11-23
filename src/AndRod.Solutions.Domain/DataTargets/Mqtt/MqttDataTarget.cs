using AndRod.Solutions.Domain.DataPoints;
using FluentValidation;

namespace AndRod.Solutions.Domain.DataTargets.Mqtt;

public sealed class MqttDataTarget : DataTarget
{
    private MqttDataTarget() { } // EF

    private MqttDataTarget(string name, MqttDataTargetConfiguration configuration)
        : base(name, configuration) { }

    public new MqttDataTargetConfiguration Configuration =>
        (MqttDataTargetConfiguration)base.Configuration;

    /// <summary>
    /// Changes the broker, topics and minimum quality of this data target. The configuration keeps its identity;
    /// only its values change.
    /// </summary>
    public void Reconfigure(
        Uri brokerUrl,
        IEnumerable<MqttTopicLevel> topicLevels,
        DataQuality minimumQuality,
        IEnumerable<MqttTopicLevel>? rejectedTopicLevels
    ) => Configuration.Update(brokerUrl, topicLevels, minimumQuality, rejectedTopicLevels);

    public static MqttDataTarget Create(string name, MqttDataTargetConfiguration configuration)
    {
        return new MqttDataTarget(name, configuration);
    }
}

internal sealed class MqttDataTargetValidator : AbstractValidator<MqttDataTarget>
{
    public MqttDataTargetValidator(
        IValidator<DataTarget> dataTargetValidator,
        IValidator<MqttDataTargetConfiguration> dataTargetConfigurationValidator
    )
    {
        Include(dataTargetValidator);

        RuleFor(x => x.Configuration)
            .NotNull()
            .WithMessage("MqttDataTarget configuration must not be null.")
            .SetValidator(dataTargetConfigurationValidator);
    }
}
