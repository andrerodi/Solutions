namespace AndRod.Solutions.Domain.DataTargets.Mqtt;

/// <summary>What a <see cref="MqttTopicLevel"/> is filled with when a value is published.</summary>
public enum MqttTopicLevelKind
{
    /// <summary>Fixed text, e.g. <c>plant</c>.</summary>
    Text = 0,

    /// <summary>The id of the data source the value was read from.</summary>
    SourceId = 1,

    /// <summary>The id of the configured variable the value belongs to.</summary>
    VariableId = 2,

    /// <summary>The variable's path within its source, e.g. <c>ns=2;s=Machine1.Temperature</c>.</summary>
    Path = 3,

    /// <summary>The human readable name of the variable, e.g. <c>Temperature</c>.</summary>
    VariableName = 4,

    /// <summary>The name of the data source the value was read from, e.g. <c>Press-01</c>.</summary>
    SourceName = 5,
}

/// <summary>
/// One level of an MQTT topic, i.e. the part between two <c>/</c>. A topic is composed of an ordered
/// list of levels, e.g. <c>[Text "plant", SourceName, VariableName]</c> publishes to <c>plant/Press-01/Temperature</c>.
/// </summary>
/// <remarks>
/// Values filled in per data point are percent-encoded by the publisher (<c>/</c>, <c>+</c>, <c>#</c>, <c>NUL</c>
/// and <c>%</c>), so they always stay a single level and different values never share a topic,
/// e.g. <c>Line1/Motor</c> is published as <c>Line1%2FMotor</c>.
/// </remarks>
public sealed record MqttTopicLevel
{
    /// <summary>A level filled with the data source id.</summary>
    public static MqttTopicLevel SourceId { get; } = new(MqttTopicLevelKind.SourceId, null);

    /// <summary>A level filled with the variable id.</summary>
    public static MqttTopicLevel VariableId { get; } = new(MqttTopicLevelKind.VariableId, null);

    /// <summary>A level filled with the variable's path.</summary>
    public static MqttTopicLevel Path { get; } = new(MqttTopicLevelKind.Path, null);

    /// <summary>A level filled with the variable's name.</summary>
    public static MqttTopicLevel VariableName { get; } = new(MqttTopicLevelKind.VariableName, null);

    /// <summary>A level filled with the data source's name.</summary>
    public static MqttTopicLevel SourceName { get; } = new(MqttTopicLevelKind.SourceName, null);

    private MqttTopicLevel(MqttTopicLevelKind kind, string? text) // also used by EF
    {
        Kind = kind;
        Text = text;
    }

    /// <summary>What this level is filled with.</summary>
    public MqttTopicLevelKind Kind { get; private init; }

    /// <summary>The fixed text if <see cref="Kind"/> is <see cref="MqttTopicLevelKind.Text"/>; otherwise <c>null</c>.</summary>
    public string? Text { get; private init; }

    /// <summary>A level with fixed text, e.g. <c>plant</c>.</summary>
    public static MqttTopicLevel Literal(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return new MqttTopicLevel(MqttTopicLevelKind.Text, text);
    }

    /// <summary>
    /// Creates a level from a kind and text as entered in a form. <paramref name="text"/> is only used
    /// for <see cref="MqttTopicLevelKind.Text"/> and ignored otherwise.
    /// </summary>
    public static MqttTopicLevel Create(MqttTopicLevelKind kind, string? text = null) =>
        kind switch
        {
            MqttTopicLevelKind.Text => Literal(text ?? string.Empty),
            MqttTopicLevelKind.SourceId => SourceId,
            MqttTopicLevelKind.VariableId => VariableId,
            MqttTopicLevelKind.Path => Path,
            MqttTopicLevelKind.VariableName => VariableName,
            MqttTopicLevelKind.SourceName => SourceName,
            _ => new MqttTopicLevel(kind, null), // rejected by the validator
        };

    /// <summary>The text for fixed levels, otherwise the kind in braces, e.g. <c>{sourceId}</c>.</summary>
    public override string ToString() =>
        Kind switch
        {
            MqttTopicLevelKind.Text => Text ?? string.Empty,
            MqttTopicLevelKind.SourceId => "{sourceId}",
            MqttTopicLevelKind.VariableId => "{variableId}",
            MqttTopicLevelKind.Path => "{path}",
            MqttTopicLevelKind.VariableName => "{variableName}",
            MqttTopicLevelKind.SourceName => "{sourceName}",
            _ => $"{{{Kind}}}",
        };
}
