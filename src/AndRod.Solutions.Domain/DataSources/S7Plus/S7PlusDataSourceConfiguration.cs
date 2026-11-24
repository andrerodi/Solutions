using AndRod.Solutions.Base.Domain.ValueObjects;
using FluentValidation;

namespace AndRod.Solutions.Domain.DataSources.S7Plus;

/// <summary>
/// Represents the configuration settings of an S7comm-Plus (Siemens PLC) data source:
/// the PLC host, security mode, credentials and the polling intervals.
/// </summary>
public sealed class S7PlusDataSourceConfiguration : DataSourceConfiguration
{
    /// <summary>The shortest <see cref="PollInterval"/> allowed.</summary>
    public static readonly TimeSpan MinPollInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>The longest <see cref="PollInterval"/> allowed.</summary>
    public static readonly TimeSpan MaxAllowedPollInterval = TimeSpan.FromMinutes(1);

    /// <summary>The longest <see cref="MaxPollInterval"/> allowed.</summary>
    public static readonly TimeSpan MaxAllowedMaxPollInterval = TimeSpan.FromMinutes(2);

#pragma warning disable CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider adding the 'required' modifier or declaring as nullable.
    private S7PlusDataSourceConfiguration() { } // EF
#pragma warning restore CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider adding the 'required' modifier or declaring as nullable.

    private S7PlusDataSourceConfiguration(
        string host,
        S7PlusSecurityMode securityMode,
        string userName,
        Secret password,
        TimeSpan pollInterval,
        TimeSpan maxPollInterval
    )
        : base(DataSourceConfigurationId.New())
    {
        Update(host, securityMode, userName, password, pollInterval, maxPollInterval);
    }

    /// <summary>Changes the values in place, see <see cref="S7PlusDataSource.Reconfigure"/>.</summary>
    internal void Update(
        string host,
        S7PlusSecurityMode securityMode,
        string userName,
        Secret password,
        TimeSpan pollInterval,
        TimeSpan maxPollInterval
    )
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(userName);
        ArgumentNullException.ThrowIfNull(password);

        Host = host;
        SecurityMode = securityMode;
        UserName = userName;
        Password = password;
        PollInterval = pollInterval;
        MaxPollInterval = maxPollInterval;
    }

    /// <summary>The host name or IP address of the PLC.</summary>
    public string Host { get; private set; } = null!;

    public S7PlusSecurityMode SecurityMode { get; private set; }

    /// <summary>The user name used to log in to the PLC; empty for none.</summary>
    public string UserName { get; private set; } = null!;

    /// <summary>
    /// The password sent to the PLC. It must be readable in plain text to log in, so it is a
    /// <see cref="Secret"/> (encrypted at rest by the persistence layer). <see cref="Secret.Empty"/> means no password.
    /// </summary>
    public Secret Password { get; private set; } = null!;

    /// <summary>How often the variables are read.</summary>
    public TimeSpan PollInterval { get; private set; }

    /// <summary>
    /// The longest acceptable time between two reads of a value: the promise the health check watches ("no value is
    /// older than this"). Missing it makes the data source Degraded or Unhealthy but does not change data quality, and
    /// unchanged values are still not published again.
    /// </summary>
    public TimeSpan MaxPollInterval { get; private set; }

    /// <summary>Creates a new <see cref="S7PlusDataSourceConfiguration"/>.</summary>
    public static S7PlusDataSourceConfiguration Create(
        string host,
        S7PlusSecurityMode securityMode,
        string userName,
        Secret password,
        TimeSpan pollInterval,
        TimeSpan maxPollInterval
    )
    {
        return new S7PlusDataSourceConfiguration(
            host,
            securityMode,
            userName,
            password,
            pollInterval,
            maxPollInterval
        );
    }

    /// <summary>Creates a new <see cref="S7PlusDataSourceConfiguration"/> with default values.</summary>
    public static S7PlusDataSourceConfiguration Create()
    {
        return new S7PlusDataSourceConfiguration(
            "localhost",
            S7PlusSecurityMode.Auto,
            string.Empty,
            Secret.Empty,
            TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(2)
        );
    }
}

/// <summary>
/// Validator for the <see cref="S7PlusDataSourceConfiguration"/> class,
/// ensuring that its properties meet the validation rules specific to S7comm-Plus data sources.
/// </summary>
internal sealed class S7PlusDataSourceConfigurationValidator : AbstractValidator<S7PlusDataSourceConfiguration>
{
    public S7PlusDataSourceConfigurationValidator(IValidator<DataSourceConfiguration> dataSourceConfigurationValidator)
    {
        // Use base validator
        Include(dataSourceConfigurationValidator);

        RuleFor(x => x.Host).NotEmpty().WithMessage("Host is required.");

        RuleFor(x => x.SecurityMode).IsInEnum().WithMessage("Security mode is invalid.");

        RuleFor(x => x.UserName).NotNull().WithMessage("User name is required.");

        RuleFor(x => x.Password).NotNull().WithMessage("Password is required.");

        RuleFor(x => x.PollInterval)
            .InclusiveBetween(
                S7PlusDataSourceConfiguration.MinPollInterval,
                S7PlusDataSourceConfiguration.MaxAllowedPollInterval
            )
            .WithMessage("Poll interval must be between 100 ms and 1 min.");

        RuleFor(x => x.MaxPollInterval)
            .GreaterThanOrEqualTo(x => x.PollInterval)
            .WithMessage("Max poll interval must not be shorter than the poll interval.")
            .LessThanOrEqualTo(S7PlusDataSourceConfiguration.MaxAllowedMaxPollInterval)
            .WithMessage("Max poll interval must not exceed 2 min.");
    }
}
