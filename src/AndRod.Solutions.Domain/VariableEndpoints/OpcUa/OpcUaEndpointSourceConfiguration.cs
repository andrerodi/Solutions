using AndRod.Solutions.Base.Domain.ValueObjects;
using FluentValidation;

namespace AndRod.Solutions.Domain.VariableEndpoints.OpcUa;

/// <summary>
/// Represents the configuration settings for an OPC UA endpoint source.
/// This class encapsulates the necessary parameters required to establish
/// a connection to an OPC UA server, including the endpoint URL, security policy, and user credentials.
/// </summary>
public sealed class OpcUaEndpointSourceConfiguration : EndpointSourceConfiguration
{
#pragma warning disable CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider adding the 'required' modifier or declaring as nullable.
    private OpcUaEndpointSourceConfiguration() { } // EF
#pragma warning restore CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider adding the 'required' modifier or declaring as nullable.

    private OpcUaEndpointSourceConfiguration(
        Uri endpointUrl,
        string securityPolicy,
        string userName,
        PasswordHash passwordHash
    )
        : base(EndpointSourceConfigurationId.New())
    {
        ArgumentNullException.ThrowIfNull(endpointUrl, nameof(endpointUrl));
        ArgumentNullException.ThrowIfNull(securityPolicy, nameof(securityPolicy));
        ArgumentNullException.ThrowIfNull(userName, nameof(userName));
        ArgumentNullException.ThrowIfNull(passwordHash, nameof(passwordHash));

        EndpointUrl = endpointUrl;
        SecurityPolicy = securityPolicy;
        UserName = userName;
        PasswordHash = passwordHash;
    }

    public Uri EndpointUrl { get; private set; }
    public string SecurityPolicy { get; private set; }
    public string UserName { get; private set; }
    public PasswordHash PasswordHash { get; private set; }

    /// <summary>
    /// Creates a new instance of the <see cref="OpcUaEndpointSourceConfiguration"/> class with the specified endpoint URL and password hash.
    /// </summary>
    /// <param name="endpointUrl">The URL of the OPC UA endpoint.</param>
    /// <param name="passwordHash">The hashed password for authentication.</param>
    /// <returns>A new instance of <see cref="OpcUaEndpointSourceConfiguration"/>.</returns>
    public static OpcUaEndpointSourceConfiguration Create(
        Uri endpointUrl,
        PasswordHash passwordHash
    )
    {
        return new OpcUaEndpointSourceConfiguration(
            endpointUrl,
            string.Empty,
            string.Empty,
            passwordHash
        );
    }
}

/// <summary>
/// Validator for the <see cref="OpcUaEndpointSourceConfiguration"/> class,
/// ensuring that its properties meet the defined validation rules specific to OPC UA endpoint sources.
/// </summary>
internal sealed class OpcUaEndpointSourceConfigurationValidator
    : AbstractValidator<OpcUaEndpointSourceConfiguration>
{
    public OpcUaEndpointSourceConfigurationValidator(
        IValidator<EndpointSourceConfiguration> endpointSourceConfigurationValidator
    )
    {
        // Use base validator
        Include(endpointSourceConfigurationValidator);

        RuleFor(x => x.EndpointUrl)
            .NotEmpty()
            .WithMessage("Endpoint URL is required.")
            .Must(uri => uri.IsAbsoluteUri)
            .WithMessage("Endpoint URL must be an absolute URI.");

        RuleFor(x => x.SecurityPolicy).NotEmpty().WithMessage("Security policy is required.");

        RuleFor(x => x.UserName).NotEmpty().WithMessage("User name is required.");

        RuleFor(x => x.PasswordHash).NotNull().WithMessage("Password hash is required.");
    }
}
