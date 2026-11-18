using FluentValidation;

namespace AndRod.Solutions.Domain.DataTargets.Mqtt;

public sealed class MqttDataTargetConfiguration : DataTargetConfiguration
{
    /// <summary>URI scheme for plain-text MQTT connections.</summary>
    public const string UriSchemeMqtt = "mqtt";

    /// <summary>URI scheme for TLS-secured MQTT connections.</summary>
    public const string UriSchemeMqtts = "mqtts";

#pragma warning disable CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider adding the 'required' modifier or declaring as nullable.
    private MqttDataTargetConfiguration() { } // EF
#pragma warning restore CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider adding the 'required' modifier or declaring as nullable.

    private MqttDataTargetConfiguration(Uri brokerUrl, string topic)
        : base(DataTargetConfigurationId.New())
    {
        ArgumentNullException.ThrowIfNull(brokerUrl, nameof(brokerUrl));
        ArgumentNullException.ThrowIfNull(topic, nameof(topic));

        BrokerUrl = brokerUrl;
        Topic = topic;
    }

    /// <summary>
    /// Creates a new instance of <see cref="MqttDataTargetConfiguration"/> with the specified broker address and topic.
    /// </summary>
    /// <param name="brokerAddress">The URL of the MQTT broker to which the data target will connect.</param>
    /// <param name="topic">The topic to which the data target will publish messages.</param>
    /// <returns>A new instance of <see cref="MqttDataTargetConfiguration"/>.</returns>
    public static MqttDataTargetConfiguration Create(Uri brokerAddress, string topic)
    {
        return new MqttDataTargetConfiguration(brokerAddress, topic);
    }

    /// <summary>
    /// The URL of the MQTT broker to which the data target will connect.
    /// This URL is used to establish a connection with the broker for publishing and subscribing to messages.
    /// </summary>
    public Uri BrokerUrl { get; private set; }

    /// <summary>
    /// The topic to which the data target will publish messages.
    /// </summary>
    public string Topic { get; private set; }
}

internal sealed class MqttDataTargetConfigurationValidator
    : AbstractValidator<MqttDataTargetConfiguration>
{
    public MqttDataTargetConfigurationValidator(
        IValidator<DataTargetConfiguration> dataTargetConfigurationValidator
    )
    {
        Include(dataTargetConfigurationValidator);

        RuleFor(x => x.BrokerUrl)
            .NotNull()
            .WithMessage("Broker URL must not be null.")
            .Must(uri =>
                uri.IsAbsoluteUri
                && uri.Scheme
                    is MqttDataTargetConfiguration.UriSchemeMqtt
                        or MqttDataTargetConfiguration.UriSchemeMqtts
            )
            .WithMessage(
                $"Broker URL must use the '{MqttDataTargetConfiguration.UriSchemeMqtt}' or '{MqttDataTargetConfiguration.UriSchemeMqtts}' scheme."
            );

        RuleFor(x => x.Topic)
            .NotEmpty()
            .WithMessage("Topic must not be empty.")
            .MinimumLength(1)
            .WithMessage("Topic must be at least 1 character long.");
    }
}