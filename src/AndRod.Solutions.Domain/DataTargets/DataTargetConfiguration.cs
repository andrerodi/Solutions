using AndRod.Solutions.Base.Domain.Entities;
using AndRod.Solutions.Base.Domain.Identifiers;
using FluentValidation;
using Vogen;

namespace AndRod.Solutions.Domain.DataTargets;

[ValueObject<Guid>(conversions: Conversions.SystemTextJson)]
public readonly partial struct DataTargetConfigurationId
    : IStronglyTypedId<DataTargetConfigurationId, Guid>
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
    protected DataTargetConfiguration(DataTargetConfigurationId id)
        : base(id) { }
}

internal sealed class DataTargetConfigurationValidator : AbstractValidator<DataTargetConfiguration>
{
    public DataTargetConfigurationValidator(IValidator<IEntity> entityValidator)
    {
        Include(entityValidator);
    }
}
