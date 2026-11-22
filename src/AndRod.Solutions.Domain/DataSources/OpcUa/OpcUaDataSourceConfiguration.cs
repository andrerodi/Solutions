using AndRod.Solutions.Base.Domain.ValueObjects;
using FluentValidation;

namespace AndRod.Solutions.Domain.DataSources.OpcUa;

/// <summary>
/// Represents the configuration settings for an OPC UA endpoint source.
/// This class encapsulates the necessary parameters required to establish
/// a connection to an OPC UA server, including the endpoint URL, security policy, and user credentials.
/// </summary>
public sealed class OpcUaDataSourceConfiguration : DataSourceConfiguration
{
#pragma warning disable CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider adding the 'required' modifier or declaring as nullable.
    private OpcUaDataSourceConfiguration() { } // EF
#pragma warning restore CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider adding the 'required' modifier or declaring as nullable.

    private OpcUaDataSourceConfiguration(
        Uri endpointUrl,
        string securityPolicy,
        string userName,
        Secret password
    )
        : base(DataSourceConfigurationId.New())
    {
        ArgumentNullException.ThrowIfNull(endpointUrl, nameof(endpointUrl));
        ArgumentNullException.ThrowIfNull(securityPolicy, nameof(securityPolicy));
        ArgumentNullException.ThrowIfNull(userName, nameof(userName));
        ArgumentNullException.ThrowIfNull(password, nameof(password));

        EndpointUrl = endpointUrl;
        SecurityPolicy = securityPolicy;
        UserName = userName;
        Password = password;
    }

    /// <summary>Changes the values in place, see <see cref="OpcUaDataSource.Reconfigure"/>.</summary>
    internal void Update(Uri endpointUrl, string securityPolicy, string userName, Secret password)
    {
        ArgumentNullException.ThrowIfNull(endpointUrl, nameof(endpointUrl));
        ArgumentNullException.ThrowIfNull(securityPolicy, nameof(securityPolicy));
        ArgumentNullException.ThrowIfNull(userName, nameof(userName));
        ArgumentNullException.ThrowIfNull(password, nameof(password));

        EndpointUrl = endpointUrl;
        SecurityPolicy = securityPolicy;
        UserName = userName;
        Password = password;
    }

    public Uri EndpointUrl { get; private set; }
    public string SecurityPolicy { get; private set; }
    public string UserName { get; private set; }

    /// <summary>
    /// The password sent to the OPC UA server. It must be readable in plain text to log in, so it is a
    /// <see cref="Secret"/> (encrypted at rest by the persistence layer), not a <see cref="PasswordHash"/>.
    /// <see cref="Secret.Empty"/> means no password, e.g. anonymous access.
    /// </summary>
    public Secret Password { get; private set; }

    /// <summary>
    /// Creates a new instance of the <see cref="OpcUaDataSourceConfiguration"/> class.
    /// </summary>
    /// <param name="endpointUrl">The URL of the OPC UA endpoint.</param>
    /// <param name="securityPolicy">The OPC UA security policy, e.g. <c>None</c> or <c>Basic256Sha256</c>.</param>
    /// <param name="userName">The user name used to log in to the server.</param>
    /// <param name="password">The password used to log in to the server; <see cref="Secret.Empty"/> for none.</param>
    /// <returns>A new instance of <see cref="OpcUaDataSourceConfiguration"/>.</returns>
    public static OpcUaDataSourceConfiguration Create(
        Uri endpointUrl,
        string securityPolicy,
        string userName,
        Secret password
    )
    {
        return new OpcUaDataSourceConfiguration(endpointUrl, securityPolicy, userName, password);
    }

    /// <summary>
    /// Creates a new instance of the <see cref="OpcUaDataSourceConfiguration"/> class with default values.
    /// </summary>
    /// <returns>A new instance of <see cref="OpcUaDataSourceConfiguration"/> with default values.</returns>
    public static OpcUaDataSourceConfiguration Create()
    {
        return new OpcUaDataSourceConfiguration(
            new Uri("opc.tcp://localhost:4840"),
            "None",
            "anonymous",
            Secret.Empty
        );
    }
}

/// <summary>
/// Validator for the <see cref="OpcUaDataSourceConfiguration"/> class,
/// ensuring that its properties meet the defined validation rules specific to OPC UA endpoint sources.
/// </summary>
internal sealed class OpcUaEndpointSourceConfigurationValidator
    : AbstractValidator<OpcUaDataSourceConfiguration>
{
    public OpcUaEndpointSourceConfigurationValidator(
        IValidator<DataSourceConfiguration> endpointSourceConfigurationValidator
    )
    {
        // Use base validator
        Include(endpointSourceConfigurationValidator);

        RuleFor(x => x.EndpointUrl)
            .NotEmpty()
            .WithMessage("Endpoint URL is required.")
            .Must(uri => uri is not null && uri.IsAbsoluteUri)
            .WithMessage("Endpoint URL must be an absolute URI.");

        RuleFor(x => x.SecurityPolicy).NotEmpty().WithMessage("Security policy is required.");

        RuleFor(x => x.UserName).NotEmpty().WithMessage("User name is required.");

        RuleFor(x => x.Password).NotNull().WithMessage("Password is required.");
    }
}