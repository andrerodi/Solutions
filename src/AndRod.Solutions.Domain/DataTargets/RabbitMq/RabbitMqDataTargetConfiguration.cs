using AndRod.Solutions.Domain.DataPoints;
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

    /// <summary>
    /// AMQP 0-9-1 limits exchange names and routing keys to 255 bytes (shortstr), counted in UTF-8.
    /// </summary>
    /// <remarks>
    /// The routing key is validated as written. Placeholders such as <c>{path}</c> can make the filled-in
    /// key longer, so the publisher must check the rendered key as well.
    /// </remarks>
    public const int MaxNameLength = 255;

    /// <summary>The length of <paramref name="value"/> as AMQP counts it: in UTF-8 bytes.</summary>
    internal static int ByteLength(string value) => System.Text.Encoding.UTF8.GetByteCount(value);

#pragma warning disable CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider adding the 'required' modifier or declaring as nullable.
    private RabbitMqDataTargetConfiguration() { } // EF
#pragma warning restore CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider adding the 'required' modifier or declaring as nullable.

    private RabbitMqDataTargetConfiguration(Uri brokerUrl, string exchange, string routingKey)
        : base(DataTargetConfigurationId.New(), DataQuality.Good)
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

    /// <summary>Changes the values in place, see <see cref="RabbitMqDataTarget.Reconfigure"/>.</summary>
    internal void Update(Uri brokerUrl, string exchange, string routingKey)
    {
        ArgumentNullException.ThrowIfNull(brokerUrl, nameof(brokerUrl));
        ArgumentNullException.ThrowIfNull(exchange, nameof(exchange));
        ArgumentNullException.ThrowIfNull(routingKey, nameof(routingKey));

        BrokerUrl = brokerUrl;
        Exchange = exchange;
        RoutingKey = routingKey;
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
    /// The routing key used when publishing messages to <see cref="Exchange"/>. May contain placeholders
    /// that are filled in per value, e.g. <c>line1.{variableId}</c>, see <see cref="TopicTemplate"/>.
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
            .Must(exchange =>
                exchange is null
                || RabbitMqDataTargetConfiguration.ByteLength(exchange) <= RabbitMqDataTargetConfiguration.MaxNameLength
            )
            .WithMessage(
                $"Exchange must not exceed {RabbitMqDataTargetConfiguration.MaxNameLength} bytes (UTF-8)."
            );

        RuleFor(x => x.RoutingKey)
            .NotEmpty()
            .WithMessage("Routing key must not be empty.")
            .Must(routingKey =>
                routingKey is null
                || RabbitMqDataTargetConfiguration.ByteLength(routingKey) <= RabbitMqDataTargetConfiguration.MaxNameLength
            )
            .WithMessage(
                $"Routing key must not exceed {RabbitMqDataTargetConfiguration.MaxNameLength} bytes (UTF-8)."
            )
            .MustHaveOnlyKnownPlaceholders("Routing key");
    }
}
