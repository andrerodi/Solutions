using AndRod.Solutions.Base.Domain.Entities;
using AndRod.Solutions.Base.Domain.Identifiers;
using FluentValidation;
using Vogen;

namespace AndRod.Solutions.Domain.DataSources;

/// <summary>Identity of an <see cref="DataSourceConfiguration"/> within its <see cref="DataSource"/> aggregate.</summary>
[ValueObject<Guid>(conversions: Conversions.SystemTextJson)]
public readonly partial struct DataSourceConfigurationId
    : IStronglyTypedId<DataSourceConfigurationId, Guid>
{
    public static DataSourceConfigurationId New() => From(Guid.CreateVersion7());

    private static Validation Validate(Guid input)
    {
        return input.Validate<DataSourceConfigurationId>();
    }
}

/// <summary>
/// Represents the configuration settings for an endpoint source.
/// This abstract class serves as a base for specific endpoint source configurations,
/// encapsulating the necessary parameters required to establish connections and
/// define behaviors for various types of endpoint sources.
/// </summary>
public abstract class DataSourceConfiguration : Entity<DataSourceConfigurationId>
{
    /// <summary>Used by EF Core when rehydrating; the Id is assigned afterwards.</summary>
    protected DataSourceConfiguration() { }

    /// <summary>Used by derived factories; assigns a new identity.</summary>
    protected DataSourceConfiguration(DataSourceConfigurationId id)
        : base(id) { }
}

internal sealed class DataSourceConfigurationValidator : AbstractValidator<DataSourceConfiguration>
{
    public DataSourceConfigurationValidator(IValidator<IEntity> entityValidator)
    {
        RuleFor(x => x).SetValidator(entityValidator);
    }
}