using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using FluentValidation;

namespace AndRod.Solutions.Domain.DataSources.OpcUa;

/// <summary>
/// Represents an OPC UA endpoint source, which is a specialized type of <see cref="DataSource"/>.
/// </summary>
public sealed class OpcUaDataSource : DataSource
{
    /// <summary>
    /// Gets the configuration specific to the OPC UA endpoint source.
    /// </summary>
    public new OpcUaDataSourceConfiguration Configuration =>
        (OpcUaDataSourceConfiguration)base.Configuration;

    /// <summary>
    /// Gets the collection of <see cref="OpcUaDataSourceVariable"/> instances associated with this endpoint source.
    /// </summary>
    public IEnumerable<OpcUaDataSourceVariable> OpcUaVariableEndpoints =>
        VariableEndpoints.OfType<OpcUaDataSourceVariable>();

    private OpcUaDataSource() { } // EF

    private OpcUaDataSource(string name, OpcUaDataSourceConfiguration configuration)
        : base(name, configuration) { }

    /// <summary>
    /// Adds a new <see cref="OpcUaDataSourceVariable"/> to the collection of variable endpoints.
    /// </summary>
    public void AddVariableEndpoint(OpcUaDataSourceVariable variableEndpoint)
    {
        base.AddVariableEndpoint(variableEndpoint);
    }

    /// <summary>
    /// Creates a new instance of <see cref="OpcUaDataSource"/> with the specified name and a default configuration.
    /// </summary>
    /// <param name="name">The name of the endpoint source.</param>
    /// <returns>A new instance of <see cref="OpcUaDataSource"/>.</returns
    public static OpcUaDataSource Create(string name)
    {
        var configuration = OpcUaDataSourceConfiguration.Create();
        return new OpcUaDataSource(name, configuration);
    }

    /// <summary>
    /// Creates a new instance of <see cref="OpcUaDataSource"/> with the specified name and configuration.
    /// </summary>
    /// <param name="name">The name of the endpoint source.</param>
    /// <param name="configuration">The configuration for the endpoint source.</param>
    /// <returns>A new instance of <see cref="OpcUaDataSource"/>.</returns
    public static OpcUaDataSource Create(string name, OpcUaDataSourceConfiguration configuration)
    {
        return new OpcUaDataSource(name, configuration);
    }
}

/// <summary>
/// Validator for the <see cref="OpcUaDataSource"/> class,
/// ensuring that its properties meet the required validation rules.
/// </summary>
internal sealed class OpcUaDataSourceValidator : AbstractValidator<OpcUaDataSource>
{
    public OpcUaDataSourceValidator(
        IValidator<DataSource> endpointSourceValidator,
        IValidator<OpcUaDataSourceConfiguration> opcUaEndpointSourceConfigurationValidator,
        IValidator<OpcUaDataSourceVariable> opcUaVariableEndpointValidator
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
            .Must(x => x.All(v => v is OpcUaDataSourceVariable))
            .WithMessage("All VariableEndpoints must be of type OpcUaVariableEndpoint.");

        RuleForEach(x => x.OpcUaVariableEndpoints).SetValidator(opcUaVariableEndpointValidator);
    }
}