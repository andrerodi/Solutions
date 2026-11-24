using System.Globalization;
using Ardalis.Result;

namespace AndRod.Solutions.Infrastructure.S7Plus.Polling;

internal sealed record PollBudgetParticipant(
    string SourceName,
    TimeSpan PollInterval,
    TimeSpan MaxPollInterval,
    bool IsChangedSource
);

/// <summary>Rejects configurations whose slowest expected pass would exceed a source's max poll interval.</summary>
internal static class PollBudget
{
    private const double WorstPassFactor = 1.5;
    private const long RoundToMs = 50;

    public static Result Evaluate(TimeSpan medianRead, int tagCount, IReadOnlyList<PollBudgetParticipant> participants)
    {
        var worstPass = medianRead * WorstPassFactor;
        var median = Whole(medianRead);
        var tags = tagCount.ToString("N0", CultureInfo.InvariantCulture);

        foreach (
            var p in participants
                .OrderByDescending(x => x.IsChangedSource)
                .ThenBy(x => x.SourceName, StringComparer.Ordinal)
        )
        {
            if (p.PollInterval + worstPass <= p.MaxPollInterval)
                continue;

            var message = p.IsChangedSource
                ? $"Reading {tags} tags takes about {median} ms; with a poll interval of {Whole(p.PollInterval)} ms the max poll interval must be at least {Needed(p.PollInterval + worstPass)} ms."
                : $"Would break '{p.SourceName}' (poll {Whole(p.PollInterval)} ms, max {Whole(p.MaxPollInterval)} ms): reading {tags} tags takes about {median} ms.";
            return Result.Invalid(new ValidationError(message));
        }

        return Result.Success();
    }

    private static string Whole(TimeSpan t) =>
        Math.Round(t.TotalMilliseconds, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);

    private static string Needed(TimeSpan t)
    {
        var ms = (long)Math.Ceiling(t.TotalMilliseconds);
        return ((ms + RoundToMs - 1) / RoundToMs * RoundToMs).ToString(CultureInfo.InvariantCulture);
    }
}
