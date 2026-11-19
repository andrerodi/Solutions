using FluentValidation;

namespace AndRod.Solutions.Domain.DataTargets;

internal static class TopicTemplateValidation
{
    /// <summary>
    /// Fails if the template uses a placeholder that is not in <see cref="TopicTemplate.KnownPlaceholders"/>,
    /// or contains braces that do not form a placeholder (see <see cref="TopicTemplate.HasMalformedPlaceholders"/>).
    /// </summary>
    /// <param name="displayName">How the property is named in the message, e.g. <c>Topic</c>.</param>
    public static IRuleBuilderOptions<T, string> MustHaveOnlyKnownPlaceholders<T>(
        this IRuleBuilder<T, string> ruleBuilder,
        string displayName
    )
    {
        return ruleBuilder
            .Must(
                (_, template, context) =>
                {
                    if (template is null)
                    {
                        return true;
                    }

                    IReadOnlyList<string> unknown = TopicTemplate.Parse(template).UnknownPlaceholders;

                    if (unknown.Count == 0)
                    {
                        return true;
                    }

                    context.MessageFormatter.AppendArgument(
                        "Unknown",
                        string.Join(", ", unknown.Select(p => $"{{{p}}}"))
                    );
                    return false;
                }
            )
            .WithMessage(
                $"{displayName} contains unknown placeholder(s) {{Unknown}}. Known placeholders are: "
                    + string.Join(", ", TopicTemplate.KnownPlaceholders.Select(p => $"{{{p}}}"))
                    + "."
            )
            .Must(template => template is null || !TopicTemplate.Parse(template).HasMalformedPlaceholders)
            .WithMessage(
                $"{displayName} contains '{{' or '}}' that is not part of a placeholder. Placeholders are written as "
                    + string.Join(", ", TopicTemplate.KnownPlaceholders.Select(p => $"{{{p}}}"))
                    + "."
            );
    }
}
