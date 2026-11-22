using System.Text;
using System.Text.RegularExpressions;

namespace AndRod.Solutions.Domain.DataTargets;

/// <summary>
/// A topic or routing key with placeholders that are filled in for each published value,
/// e.g. <c>plant/{sourceId}/{variableId}</c>. Text without placeholders is used as is.
/// </summary>
/// <remarks>
/// Placeholders are written as <c>{name}</c>, see <see cref="KnownPlaceholders"/>. Parse once and
/// render per value; <see cref="Render"/> does not allocate for templates without placeholders.
/// </remarks>
public sealed partial class TopicTemplate
{
    /// <summary>The id of the data source the value was read from.</summary>
    public const string SourceIdPlaceholder = "sourceId";

    /// <summary>The id of the configured variable the value belongs to.</summary>
    public const string VariableIdPlaceholder = "variableId";

    /// <summary>The variable's path within its source, e.g. <c>ns=2;s=Machine1.Temperature</c>.</summary>
    public const string PathPlaceholder = "path";

    /// <summary>The name of the data source the value was read from, e.g. <c>Press-01</c>.</summary>
    public const string SourceNamePlaceholder = "sourceName";

    /// <summary>The human readable name of the variable, e.g. <c>Temperature</c>.</summary>
    public const string VariableNamePlaceholder = "variableName";

    /// <summary>All placeholder names a template may use.</summary>
    public static IReadOnlyList<string> KnownPlaceholders { get; } =
        [
            SourceIdPlaceholder,
            SourceNamePlaceholder,
            VariableIdPlaceholder,
            VariableNamePlaceholder,
            PathPlaceholder,
        ];

    private readonly Segment[] _segments;

    private TopicTemplate(string template, Segment[] segments)
    {
        Template = template;
        _segments = segments;
    }

    /// <summary>The template as written, e.g. <c>plant/{sourceId}/{variableId}</c>.</summary>
    public string Template { get; }

    /// <summary>The distinct placeholder names used, in order of first appearance.</summary>
    public IReadOnlyList<string> Placeholders =>
        [.. _segments.Where(s => s.IsPlaceholder).Select(s => s.Text).Distinct(StringComparer.Ordinal)];

    /// <summary>The placeholder names used that are not in <see cref="KnownPlaceholders"/>.</summary>
    public IReadOnlyList<string> UnknownPlaceholders =>
        [.. Placeholders.Where(p => !KnownPlaceholders.Contains(p, StringComparer.Ordinal))];

    /// <summary>
    /// Whether the literal text contains <c>{</c> or <c>}</c>, i.e. something that looks like a placeholder
    /// but is not one, e.g. <c>{variable_id}</c>, <c>{ path }</c> or an unclosed <c>{sourceId</c>.
    /// Such text would otherwise be published literally.
    /// </summary>
    public bool HasMalformedPlaceholders =>
        _segments.Any(s => !s.IsPlaceholder && s.Text.AsSpan().IndexOfAny('{', '}') >= 0);

    /// <summary>Splits <paramref name="template"/> into literal text and <c>{name}</c> placeholders.</summary>
    public static TopicTemplate Parse(string template)
    {
        ArgumentNullException.ThrowIfNull(template);

        List<Segment> segments = [];
        int position = 0;

        foreach (Match match in PlaceholderRegex().Matches(template))
        {
            if (match.Index > position)
            {
                segments.Add(new Segment(template[position..match.Index], IsPlaceholder: false));
            }

            segments.Add(new Segment(match.Groups[1].Value, IsPlaceholder: true));
            position = match.Index + match.Length;
        }

        if (position < template.Length)
        {
            segments.Add(new Segment(template[position..], IsPlaceholder: false));
        }

        return new TopicTemplate(template, [.. segments]);
    }

    /// <summary>
    /// Replaces every placeholder with the value <paramref name="resolve"/> returns for its name.
    /// A placeholder for which <paramref name="resolve"/> returns <c>null</c> is kept as written.
    /// </summary>
    public string Render(Func<string, string?> resolve)
    {
        ArgumentNullException.ThrowIfNull(resolve);

        if (_segments is [] or [{ IsPlaceholder: false }])
        {
            return Template;
        }

        StringBuilder builder = new(Template.Length + 32);

        foreach (Segment segment in _segments)
        {
            builder.Append(
                segment.IsPlaceholder
                    ? resolve(segment.Text) ?? $"{{{segment.Text}}}"
                    : segment.Text
            );
        }

        return builder.ToString();
    }

    public override string ToString() => Template;

    [GeneratedRegex(@"\{([A-Za-z][A-Za-z0-9]*)\}")]
    private static partial Regex PlaceholderRegex();

    private readonly record struct Segment(string Text, bool IsPlaceholder);
}
