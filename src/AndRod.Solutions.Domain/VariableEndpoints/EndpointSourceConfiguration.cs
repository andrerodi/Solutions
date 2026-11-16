using AndRod.Solutions.Base.Domain.Entities;
using AndRod.Solutions.Base.Domain.Identifiers;
using FluentValidation;
using Vogen;

namespace AndRod.Solutions.Domain.VariableEndpoints;

/// <summary>Identity of an <see cref="EndpointSourceConfiguration"/> within its <see cref="EndpointSource"/> aggregate.</summary>
[ValueObject<Guid>(conversions: Conversions.SystemTextJson)]
public readonly partial struct EndpointSourceConfigurationId
    : IStronglyTypedId<EndpointSourceConfigurationId, Guid>
{
    public static EndpointSourceConfigurationId New() => From(Guid.CreateVersion7());

    private static Validation Validate(Guid input)
    {
        return input.Validate<EndpointSourceConfigurationId>();
    }
}

/// <summary>
/// Represents the configuration settings for an endpoint source.
/// This abstract class serves as a base for specific endpoint source configurations,
/// encapsulating the necessary parameters required to establish connections and
/// define behaviors for various types of endpoint sources.
/// </summary>
public abstract class EndpointSourceConfiguration : Entity<EndpointSourceConfigurationId>
{
    /// <summary>Used by EF Core when rehydrating; the Id is assigned afterwards.</summary>
    protected EndpointSourceConfiguration() { }

    /// <summary>Used by derived factories; assigns a new identity.</summary>
    protected EndpointSourceConfiguration(EndpointSourceConfigurationId id)
        : base(id) { }
}

internal sealed class EndpointSourceConfigurationValidator
    : AbstractValidator<EndpointSourceConfiguration>
{
    public EndpointSourceConfigurationValidator(IValidator<IEntity> entityValidator)
    {
        RuleFor(x => x).SetValidator(entityValidator);
    }
}
