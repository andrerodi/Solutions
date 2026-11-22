using AndRod.Solutions.Base.Domain.ValueObjects;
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
    /// Does nothing if the source already has a variable with the same path.
    /// </summary>
    /// <returns><c>true</c> if it was added; <c>false</c> if its path is already present.</returns>
    public bool AddVariableEndpoint(OpcUaDataSourceVariable variableEndpoint) =>
        base.AddVariableEndpoint(variableEndpoint);

    /// <summary>
    /// Removes an <see cref="OpcUaDataSourceVariable"/> from the collection of variable endpoints.
    /// </summary>
    /// <returns><c>true</c> if it was removed; <c>false</c> if the source did not contain it.</returns>
    public bool RemoveVariableEndpoint(OpcUaDataSourceVariable variableEndpoint) =>
        base.RemoveVariableEndpoint(variableEndpoint);

    /// <summary>
    /// Changes the server and login of this data source. The configuration keeps its identity; only its values change.
    /// </summary>
    public void Reconfigure(Uri endpointUrl, string securityPolicy, string userName, Secret password) =>
        Configuration.Update(endpointUrl, securityPolicy, userName, password);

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
        IValidator<OpcUaDataSourceConfiguration> opcUaEndpointSourceConfigurationValidator
    )
    {
        // Use base validator. It already checks that the configuration is not null and runs the general
        // variable rules on every variable, so only the OPC UA specific rules are added here.
        Include(endpointSourceValidator);

        RuleFor(x => x.Configuration).SetValidator(opcUaEndpointSourceConfigurationValidator);

        RuleFor(x => x.VariableEndpoints)
            .NotNull()
            .WithMessage("VariableEndpoints collection cannot be null.")
            .Must(x => x.All(v => v is OpcUaDataSourceVariable))
            .WithMessage("All VariableEndpoints must be of type OpcUaVariableEndpoint.");

        // Not the full OpcUaDataSourceVariableValidator: it includes the general variable rules, which
        // would report every general error twice.
        RuleForEach(x => x.OpcUaVariableEndpoints)
            .Must(variable => OpcUaDataSourceVariableValidator.IsValidNodeId(variable.Path))
            .WithMessage(OpcUaDataSourceVariableValidator.INVALID_PATH_MESSAGE)
            .OverridePropertyName(nameof(DataSource.VariableEndpoints));
    }
}
