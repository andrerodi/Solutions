using AndRod.Solutions.Base.Domain.ValueObjects;
using FluentValidation;

namespace AndRod.Solutions.Domain.DataSources.S7Plus;

/// <summary>
/// Represents an S7comm-Plus (Siemens PLC) data source, which is a specialized type of <see cref="DataSource"/>.
/// </summary>
public sealed class S7PlusDataSource : DataSource
{
    /// <summary>
    /// Gets the configuration specific to the S7comm-Plus data source.
    /// </summary>
    public new S7PlusDataSourceConfiguration Configuration => (S7PlusDataSourceConfiguration)base.Configuration;

    /// <summary>
    /// Gets the collection of <see cref="S7PlusDataSourceVariable"/> instances associated with this data source.
    /// </summary>
    public IEnumerable<S7PlusDataSourceVariable> S7PlusVariableEndpoints =>
        VariableEndpoints.OfType<S7PlusDataSourceVariable>();

    private S7PlusDataSource() { } // EF

    private S7PlusDataSource(string name, S7PlusDataSourceConfiguration configuration)
        : base(name, configuration) { }

    /// <summary>
    /// Adds a new <see cref="S7PlusDataSourceVariable"/> to the collection of variable endpoints.
    /// Does nothing if the source already has a variable with the same path.
    /// </summary>
    /// <returns><c>true</c> if it was added; <c>false</c> if its path is already present.</returns>
    public bool AddVariableEndpoint(S7PlusDataSourceVariable variableEndpoint) =>
        base.AddVariableEndpoint(variableEndpoint);

    /// <summary>
    /// Removes an <see cref="S7PlusDataSourceVariable"/> from the collection of variable endpoints.
    /// </summary>
    /// <returns><c>true</c> if it was removed; <c>false</c> if the source did not contain it.</returns>
    public bool RemoveVariableEndpoint(S7PlusDataSourceVariable variableEndpoint) =>
        base.RemoveVariableEndpoint(variableEndpoint);

    /// <summary>
    /// Changes the PLC, login and polling of this data source. The configuration keeps its identity; only its values change.
    /// </summary>
    public void Reconfigure(
        string host,
        S7PlusSecurityMode securityMode,
        string userName,
        Secret password,
        TimeSpan pollInterval,
        TimeSpan maxPollInterval
    ) => Configuration.Update(host, securityMode, userName, password, pollInterval, maxPollInterval);

    /// <summary>
    /// Creates a new <see cref="S7PlusDataSource"/> with the specified name and a default configuration.
    /// </summary>
    public static S7PlusDataSource Create(string name)
    {
        return new S7PlusDataSource(name, S7PlusDataSourceConfiguration.Create());
    }

    /// <summary>
    /// Creates a new <see cref="S7PlusDataSource"/> with the specified name and configuration.
    /// </summary>
    public static S7PlusDataSource Create(string name, S7PlusDataSourceConfiguration configuration)
    {
        return new S7PlusDataSource(name, configuration);
    }
}

/// <summary>
/// Validator for the <see cref="S7PlusDataSource"/> class,
/// ensuring that its properties meet the required validation rules.
/// </summary>
internal sealed class S7PlusDataSourceValidator : AbstractValidator<S7PlusDataSource>
{
    public S7PlusDataSourceValidator(
        IValidator<DataSource> dataSourceValidator,
        IValidator<S7PlusDataSourceConfiguration> configurationValidator
    )
    {
        // Use base validator. It already checks that the configuration is not null and runs the general
        // variable rules on every variable, so only the S7comm-Plus specific rules are added here.
        Include(dataSourceValidator);

        RuleFor(x => x.Configuration).SetValidator(configurationValidator);

        RuleFor(x => x.VariableEndpoints)
            .NotNull()
            .WithMessage("VariableEndpoints collection cannot be null.")
            .Must(x => x.All(v => v is S7PlusDataSourceVariable))
            .WithMessage("All VariableEndpoints must be of type S7PlusDataSourceVariable.");
    }
}
