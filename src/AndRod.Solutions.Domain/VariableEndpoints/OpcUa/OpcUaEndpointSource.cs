using FluentValidation;

namespace AndRod.Solutions.Domain.VariableEndpoints.OpcUa;

/// <summary>
/// Represents an OPC UA endpoint source, which is a specialized type of <see cref="EndpointSource"/>.
/// </summary>
public sealed class OpcUaEndpointSource : EndpointSource
{
    public new OpcUaEndpointSourceConfiguration Configuration =>
        (OpcUaEndpointSourceConfiguration)base.Configuration;

    public IEnumerable<OpcUaVariableEndpoint> OpcUaVariableEndpoints =>
        VariableEndpoints.Cast<OpcUaVariableEndpoint>();

    private OpcUaEndpointSource() { } // EF

    private OpcUaEndpointSource(string name, OpcUaEndpointSourceConfiguration configuration)
        : base(name, configuration) { }

    /// <summary>
    /// Adds a new <see cref="OpcUaVariableEndpoint"/> to the collection of variable endpoints.
    /// </summary>
    public void AddVariableEndpoint(OpcUaVariableEndpoint variableEndpoint)
    {
        base.AddVariableEndpoint(variableEndpoint);
    }

    /// <summary>
    /// Creates a new instance of <see cref="OpcUaEndpointSource"/> with the specified name and configuration.
    /// </summary>
    /// <param name="name">The name of the endpoint source.</param>
    /// <param name="configuration">The configuration for the endpoint source.</param>
    /// <returns>A new instance of <see cref="OpcUaEndpointSource"/>.</returns
    public static OpcUaEndpointSource Create(
        string name,
        OpcUaEndpointSourceConfiguration configuration
    )
    {
        return new OpcUaEndpointSource(name, configuration);
    }
}

/// <summary>
/// Validator for the <see cref="OpcUaEndpointSource"/> class,
/// ensuring that its properties meet the required validation rules.
/// </summary>
internal sealed class OpcUaEndpointSourceValidator : AbstractValidator<OpcUaEndpointSource>
{
    public OpcUaEndpointSourceValidator(
        IValidator<EndpointSource> endpointSourceValidator,
        IValidator<OpcUaEndpointSourceConfiguration> opcUaEndpointSourceConfigurationValidator,
        IValidator<OpcUaVariableEndpoint> opcUaVariableEndpointValidator
    )
    {
        // Use base validator
        Include(endpointSourceValidator);

        RuleFor(x => x.Configuration)
            .NotNull()
            .SetValidator(opcUaEndpointSourceConfigurationValidator);

        RuleFor(x => x.VariableEndpoints)
            .NotNull()
            .WithMessage("VariableEndpoints collection cannot be null.")
            .Must(x => x.All(v => v is OpcUaVariableEndpoint))
            .WithMessage("All VariableEndpoints must be of type OpcUaVariableEndpoint.");

        RuleForEach(x => x.OpcUaVariableEndpoints).SetValidator(opcUaVariableEndpointValidator);
    }
}
