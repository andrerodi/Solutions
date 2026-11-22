using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Domain.DataTargets;

namespace AndRod.Solutions.Application.DataTargets;

public static class TopicTemplateExtensions
{
    /// <summary>
    /// Renders <paramref name="template"/> for <paramref name="dataPoint"/>, e.g.
    /// <c>plant/{variableId}</c> becomes <c>plant/0193…</c>.
    /// </summary>
    /// <param name="escape">
    /// Makes a placeholder value safe for the protocol, e.g. replaces the <c>.</c> word separator of a
    /// RabbitMQ routing key so a path cannot add words. Applied to placeholder values only, never to the
    /// template text. (MQTT topics use <see cref="Domain.DataTargets.Mqtt.MqttTopicLevel"/>s instead.)
    /// </param>
    public static string Render(
        this TopicTemplate template,
        DataPoint dataPoint,
        Func<string, string> escape
    )
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(dataPoint);
        ArgumentNullException.ThrowIfNull(escape);

        return template.Render(name =>
            Resolve(name, dataPoint) is { } value ? escape(value) : null
        );
    }

    private static string? Resolve(string placeholder, DataPoint dataPoint) =>
        placeholder switch
        {
            TopicTemplate.SourceIdPlaceholder => dataPoint.SourceId.Value.ToString(),
            TopicTemplate.SourceNamePlaceholder => dataPoint.SourceName,
            TopicTemplate.VariableIdPlaceholder => dataPoint.VariableId.Value.ToString(),
            TopicTemplate.VariableNamePlaceholder => dataPoint.VariableName,
            TopicTemplate.PathPlaceholder => dataPoint.Path,
            _ => null,
        };
}
