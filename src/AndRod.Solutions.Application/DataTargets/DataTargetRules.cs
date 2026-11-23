using FluentValidation;

namespace AndRod.Solutions.Application.DataTargets;

/// <summary>Request rules and messages shared by the data target commands.</summary>
internal static class DataTargetRules
{
    public static string NameConflictMessage(string name) => $"A data target named '{name}' already exists.";

    /// <summary>The URL must be absolute and use one of <paramref name="schemes"/>.</summary>
    public static IRuleBuilderOptions<T, string> MustBeBrokerUrl<T>(
        this IRuleBuilder<T, string> rule,
        IReadOnlyList<string> schemes
    ) =>
        rule.NotEmpty()
            .WithMessage("Broker URL is required.")
            .Must(url => url is null || TryParseBrokerUrl(url, schemes, out _))
            .WithMessage(
                $"Broker URL must be a {string.Join(" or ", schemes.Select(s => $"{s}://"))} URL, e.g. {schemes[0]}://broker:{DefaultPort(schemes[0])}."
            );

    public static bool TryParseBrokerUrl(string url, IReadOnlyCollection<string> schemes, out Uri brokerUrl) =>
        Uri.TryCreate(url.Trim(), UriKind.Absolute, out brokerUrl!) && schemes.Contains(brokerUrl.Scheme);

    private static int DefaultPort(string scheme) =>
        scheme switch
        {
            "mqtt" => 1883,
            "mqtts" => 8883,
            "amqps" => 5671,
            _ => 5672,
        };
}
