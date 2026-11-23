using AndRod.Solutions.Domain.DataPoints;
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

    private readonly List<MqttTopicLevel> _topicLevels = [];
    private readonly List<MqttTopicLevel> _rejectedTopicLevels = [];

    private MqttDataTargetConfiguration(
        Uri brokerUrl,
        IEnumerable<MqttTopicLevel> topicLevels,
        DataQuality minimumQuality,
        IEnumerable<MqttTopicLevel>? rejectedTopicLevels
    )
        : base(DataTargetConfigurationId.New(), minimumQuality)
    {
        ArgumentNullException.ThrowIfNull(brokerUrl, nameof(brokerUrl));
        ArgumentNullException.ThrowIfNull(topicLevels, nameof(topicLevels));

        BrokerUrl = brokerUrl;
        _topicLevels = [.. topicLevels];
        _rejectedTopicLevels = [.. rejectedTopicLevels ?? []];
    }

    /// <summary>
    /// Creates a new instance of <see cref="MqttDataTargetConfiguration"/> with the specified broker address and topic.
    /// </summary>
    /// <param name="brokerAddress">The URL of the MQTT broker to which the data target will connect.</param>
    /// <param name="topicLevels">The levels the topic is composed of, in order, see <see cref="TopicLevels"/>.</param>
    /// <param name="minimumQuality">See <see cref="DataTargetConfiguration.MinimumQuality"/>.</param>
    /// <param name="rejectedTopicLevels">See <see cref="RejectedTopicLevels"/>; <c>null</c> or empty to drop rejected values.</param>
    /// <returns>A new instance of <see cref="MqttDataTargetConfiguration"/>.</returns>
    public static MqttDataTargetConfiguration Create(
        Uri brokerAddress,
        IEnumerable<MqttTopicLevel> topicLevels,
        DataQuality minimumQuality = DataQuality.Good,
        IEnumerable<MqttTopicLevel>? rejectedTopicLevels = null
    )
    {
        return new MqttDataTargetConfiguration(brokerAddress, topicLevels, minimumQuality, rejectedTopicLevels);
    }

    /// <summary>Changes the values in place, see <see cref="MqttDataTarget.Reconfigure"/>.</summary>
    internal void Update(
        Uri brokerUrl,
        IEnumerable<MqttTopicLevel> topicLevels,
        DataQuality minimumQuality,
        IEnumerable<MqttTopicLevel>? rejectedTopicLevels
    )
    {
        ArgumentNullException.ThrowIfNull(brokerUrl, nameof(brokerUrl));
        ArgumentNullException.ThrowIfNull(topicLevels, nameof(topicLevels));

        MqttTopicLevel[] levels = [.. topicLevels];
        MqttTopicLevel[] rejectedLevels = [.. rejectedTopicLevels ?? []];
        BrokerUrl = brokerUrl;
        _topicLevels.Clear();
        _topicLevels.AddRange(levels);
        _rejectedTopicLevels.Clear();
        _rejectedTopicLevels.AddRange(rejectedLevels);
        UpdateMinimumQuality(minimumQuality);
    }

    /// <summary>
    /// The URL of the MQTT broker to which the data target will connect.
    /// This URL is used to establish a connection with the broker for publishing and subscribing to messages.
    /// </summary>
    public Uri BrokerUrl { get; private set; }

    /// <summary>
    /// The levels the topic is composed of, in order. Each level is fixed text or filled in per value,
    /// e.g. <c>[Text "plant", SourceId, VariableId]</c> publishes to <c>plant/{sourceId}/{variableId}</c>.
    /// </summary>
    public IReadOnlyList<MqttTopicLevel> TopicLevels => _topicLevels;

    /// <summary>The topic as written, e.g. <c>plant/{sourceId}/{variableId}</c>; for display only.</summary>
    public string TopicDisplay => string.Join(TopicLevelSeparator, _topicLevels);

    /// <summary>
    /// The levels of the topic values worse than <see cref="DataTargetConfiguration.MinimumQuality"/> are published to,
    /// e.g. <c>[Text "plant", Text "rejected", SourceName, VariableName]</c>. Empty to drop such values.
    /// </summary>
    public IReadOnlyList<MqttTopicLevel> RejectedTopicLevels => _rejectedTopicLevels;

    /// <summary>The rejected values' topic as written; empty if they are dropped. For display only.</summary>
    public string RejectedTopicDisplay => string.Join(TopicLevelSeparator, _rejectedTopicLevels);

    /// <summary>Rejected values are published to <see cref="RejectedTopicLevels"/> if any are set.</summary>
    public override bool PublishesRejectedValues => _rejectedTopicLevels.Count > 0;

    /// <summary>Separates the levels of an MQTT topic.</summary>
    public const char TopicLevelSeparator = '/';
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
                uri is not null
                && uri.IsAbsoluteUri
                && uri.Scheme
                    is MqttDataTargetConfiguration.UriSchemeMqtt
                        or MqttDataTargetConfiguration.UriSchemeMqtts
            )
            .WithMessage(
                $"Broker URL must use the '{MqttDataTargetConfiguration.UriSchemeMqtt}' or '{MqttDataTargetConfiguration.UriSchemeMqtts}' scheme."
            );

        RuleFor(x => x.TopicLevels).NotEmpty().WithMessage("Topic must have at least one level.");

        RuleFor(x => x.TopicLevels)
            .Must(NotStartWithDollar)
            .When(x => x.TopicLevels is [_, ..])
            .WithMessage("Topic must not start with '$'; such topics are reserved for the broker.");

        RuleForEach(x => x.TopicLevels).SetValidator(new MqttTopicLevelValidator());

        RuleFor(x => x.RejectedTopicLevels)
            .Must(NotStartWithDollar)
            .When(x => x.RejectedTopicLevels is [_, ..])
            .WithMessage("Rejected values' topic must not start with '$'; such topics are reserved for the broker.");

        RuleFor(x => x.RejectedTopicLevels)
            .Must((configuration, rejected) => !rejected.SequenceEqual(configuration.TopicLevels))
            .When(x => x.RejectedTopicLevels is [_, ..])
            .WithMessage("Rejected values' topic must differ from the topic.");

        RuleForEach(x => x.RejectedTopicLevels).SetValidator(new MqttTopicLevelValidator());
    }

    private static bool NotStartWithDollar(IReadOnlyList<MqttTopicLevel> levels) =>
        levels[0] is not { Kind: MqttTopicLevelKind.Text, Text: ['$', ..] };
}

internal sealed class MqttTopicLevelValidator : AbstractValidator<MqttTopicLevel>
{
    private static readonly char[] ReservedChars =
    [
        MqttDataTargetConfiguration.TopicLevelSeparator,
        '+',
        '#',
        '\0',
    ];

    public MqttTopicLevelValidator()
    {
        RuleFor(x => x.Kind)
            .IsInEnum()
            .WithMessage("Topic level kind '{PropertyValue}' is unknown.");

        When(
            x => x.Kind == MqttTopicLevelKind.Text,
            () =>
                RuleFor(x => x.Text)
                    .NotEmpty()
                    .WithMessage("Topic level text must not be empty.")
                    .Must(text => text is null || text.IndexOfAny(ReservedChars) < 0)
                    .WithMessage("Topic level text must not contain '/', '+', '#' or NUL.")
        );
    }
}