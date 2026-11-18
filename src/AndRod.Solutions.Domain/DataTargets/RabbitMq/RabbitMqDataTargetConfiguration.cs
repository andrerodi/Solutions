using FluentValidation;

namespace AndRod.Solutions.Domain.DataTargets.RabbitMq;

/// <summary>
/// Configuration of a RabbitMQ data target: where to connect and how messages are routed.
/// </summary>
public sealed class RabbitMqDataTargetConfiguration : DataTargetConfiguration
{
    /// <summary>URI scheme for plain-text AMQP connections.</summary>
    public const string UriSchemeAmqp = "amqp";

    /// <summary>URI scheme for TLS-secured AMQP connections.</summary>
    public const string UriSchemeAmqps = "amqps";

    /// <summary>Name of RabbitMQ's default (nameless, direct) exchange.</summary>
    public const string DefaultExchange = "";

    /// <summary>AMQP 0-9-1 limits exchange names and routing keys to 255 bytes (shortstr).</summary>
    public const int MaxNameLength = 255;

#pragma warning disable CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider adding the 'required' modifier or declaring as nullable.
    private RabbitMqDataTargetConfiguration() { } // EF
#pragma warning restore CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider adding the 'required' modifier or declaring as nullable.

    private RabbitMqDataTargetConfiguration(Uri brokerUrl, string exchange, string routingKey)
        : base(DataTargetConfigurationId.New())
    {
        ArgumentNullException.ThrowIfNull(brokerUrl, nameof(brokerUrl));
        ArgumentNullException.ThrowIfNull(exchange, nameof(exchange));
        ArgumentNullException.ThrowIfNull(routingKey, nameof(routingKey));

        BrokerUrl = brokerUrl;
        Exchange = exchange;
        RoutingKey = routingKey;
    }

    /// <summary>
    /// Creates a new <see cref="RabbitMqDataTargetConfiguration"/>.
    /// </summary>
    /// <param name="brokerUrl">The AMQP URL of the broker, e.g. <c>amqp://broker:5672/vhost</c>.</param>
    /// <param name="exchange">The exchange to publish to; <see cref="DefaultExchange"/> for the default exchange.</param>
    /// <param name="routingKey">The routing key used when publishing.</param>
    public static RabbitMqDataTargetConfiguration Create(
        Uri brokerUrl,
        string exchange,
        string routingKey
    )
    {
        return new RabbitMqDataTargetConfiguration(brokerUrl, exchange, routingKey);
    }

    /// <summary>
    /// The AMQP URL of the RabbitMQ broker, including host, port and virtual host.
    /// </summary>
    public Uri BrokerUrl { get; private set; }

    /// <summary>
    /// The exchange to which messages are published. Empty means RabbitMQ's default exchange.
    /// </summary>
    public string Exchange { get; private set; }

    /// <summary>
    /// The routing key used when publishing messages to <see cref="Exchange"/>.
    /// </summary>
    public string RoutingKey { get; private set; }
}

internal sealed class RabbitMqDataTargetConfigurationValidator
    : AbstractValidator<RabbitMqDataTargetConfiguration>
{
    public RabbitMqDataTargetConfigurationValidator(
        IValidator<DataTargetConfiguration> dataTargetConfigurationValidator
    )
    {
        Include(dataTargetConfigurationValidator);

        RuleFor(x => x.BrokerUrl)
            .NotNull()
            .WithMessage("Broker URL must not be null.")
            .Must(uri =>
                uri is not null
                && uri.IsAbsoluteUri
                && uri.Scheme
                    is RabbitMqDataTargetConfiguration.UriSchemeAmqp
                        or RabbitMqDataTargetConfiguration.UriSchemeAmqps
            )
            .WithMessage(
                $"Broker URL must use the '{RabbitMqDataTargetConfiguration.UriSchemeAmqp}' or '{RabbitMqDataTargetConfiguration.UriSchemeAmqps}' scheme."
            );

        RuleFor(x => x.Exchange)
            .NotNull()
            .WithMessage("Exchange must not be null.")
            .MaximumLength(RabbitMqDataTargetConfiguration.MaxNameLength)
            .WithMessage(
                $"Exchange must not exceed {RabbitMqDataTargetConfiguration.MaxNameLength} characters."
            );

        RuleFor(x => x.RoutingKey)
            .NotEmpty()
            .WithMessage("Routing key must not be empty.")
            .MaximumLength(RabbitMqDataTargetConfiguration.MaxNameLength)
            .WithMessage(
                $"Routing key must not exceed {RabbitMqDataTargetConfiguration.MaxNameLength} characters."
            );
    }
}
