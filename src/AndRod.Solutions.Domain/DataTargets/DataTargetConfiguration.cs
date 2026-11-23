using AndRod.Solutions.Base.Domain.Entities;
using AndRod.Solutions.Base.Domain.Identifiers;
using AndRod.Solutions.Domain.DataPoints;
using FluentValidation;
using Vogen;

namespace AndRod.Solutions.Domain.DataTargets;

[ValueObject<Guid>(conversions: Conversions.SystemTextJson)]
public readonly partial struct DataTargetConfigurationId : IStronglyTypedId<DataTargetConfigurationId, Guid>
{
    public static DataTargetConfigurationId New() => From(Guid.CreateVersion7());

    private static Validation Validate(Guid input)
    {
        return input.Validate<DataTargetConfigurationId>();
    }
}

/// <summary>
/// Represents the configuration settings for a data target.
/// </summary>
public abstract class DataTargetConfiguration : Entity<DataTargetConfigurationId>
{
    /// <summary>Used by EF Core when rehydrating; the Id is assigned afterwards.</summary>
    protected DataTargetConfiguration() { }

    /// <summary>Used by derived factories; assigns a new identity.</summary>
    protected DataTargetConfiguration(DataTargetConfigurationId id, DataQuality minimumQuality)
        : base(id)
    {
        MinimumQuality = minimumQuality;
    }

    /// <summary>
    /// The worst quality a value may have to be published normally, e.g. <see cref="DataQuality.Uncertain"/>
    /// publishes good and uncertain values. Worse values are rejected: dropped, unless the target says otherwise
    /// with <see cref="PublishesRejectedValues"/>.
    /// </summary>
    public DataQuality MinimumQuality { get; private set; } = DataQuality.Good;

    /// <summary>
    /// Whether this target publishes rejected values somewhere of its own, e.g. a separate MQTT topic.
    /// <c>false</c> by default, so rejected values are dropped before they reach the publisher.
    /// </summary>
    public virtual bool PublishesRejectedValues => false;

    /// <summary>Whether a value of <paramref name="quality"/> meets <see cref="MinimumQuality"/>.</summary>
    public bool Accepts(DataQuality quality) => quality <= MinimumQuality;

    /// <summary>Whether a value of <paramref name="quality"/> is handed to the publisher at all.</summary>
    public bool Forwards(DataQuality quality) => Accepts(quality) || PublishesRejectedValues;

    /// <summary>Changes <see cref="MinimumQuality"/>; called by the derived types' <c>Update</c>.</summary>
    protected void UpdateMinimumQuality(DataQuality minimumQuality) => MinimumQuality = minimumQuality;
}

internal sealed class DataTargetConfigurationValidator : AbstractValidator<DataTargetConfiguration>
{
    public DataTargetConfigurationValidator(IValidator<IEntity> entityValidator)
    {
        Include(entityValidator);

        RuleFor(x => x.MinimumQuality).IsInEnum().WithMessage("Minimum quality '{PropertyValue}' is unknown.");
    }
}

internal static class BrokerUrlValidation
{
    /// <summary>The broker URL must be set, absolute and use one of <paramref name="schemes"/>.</summary>
    public static IRuleBuilderOptions<T, Uri> MustBeBrokerUrl<T>(
        this IRuleBuilder<T, Uri> rule,
        IReadOnlyList<string> schemes
    ) =>
        rule.NotNull()
            .WithMessage("Broker URL must not be null.")
            .Must(uri => uri is not null && uri.IsAbsoluteUri && schemes.Contains(uri.Scheme))
            .WithMessage($"Broker URL must use the {string.Join(" or ", schemes.Select(s => $"'{s}'"))} scheme.");
}
