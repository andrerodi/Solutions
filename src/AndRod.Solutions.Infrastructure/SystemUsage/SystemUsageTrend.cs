namespace AndRod.Solutions.Infrastructure.SystemUsage;

/// <summary>One point of a <see cref="SystemUsageTrend"/>: the state at its end and the rates over its span.</summary>
/// <param name="Sample">The sample the span ends with, for values that are a level (memory, queue length).</param>
/// <param name="Rates">Averaged over the whole span.</param>
/// <param name="MaxDispatchDelaySeconds">The longest thread pool dispatch delay within the span.</param>
public sealed record SystemUsagePoint(SystemUsageSample Sample, SystemUsageRates Rates, double? MaxDispatchDelaySeconds)
{
    public DateTimeOffset Timestamp => Sample.Timestamp;
}

public static class SystemUsageTrend
{
    /// <summary>
    /// The samples as at most <paramref name="maxPoints"/> points, oldest first, so a chart stays light. Each point
    /// spans the same number of sampling intervals; the last one ends with the latest sample.
    /// </summary>
    public static IEnumerable<SystemUsagePoint> Of(IReadOnlyList<SystemUsageSample> samples, int maxPoints)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPoints);

        int intervals = samples.Count - 1;

        if (intervals < 1)
        {
            return [];
        }

        int span = (intervals + maxPoints - 1) / maxPoints;
        Stack<SystemUsagePoint> points = [];

        // Backwards from the latest sample; leftover intervals at the start are dropped.
        for (int end = intervals; end - span >= 0; end -= span)
        {
            SystemUsageSample first = samples[end - span];
            SystemUsageSample last = samples[end];
            double? maxDelay = null;

            for (int i = end - span + 1; i <= end; i++)
            {
                if (samples[i].MaxDispatchDelaySeconds is { } delay)
                {
                    maxDelay = Math.Max(maxDelay ?? 0, delay);
                }
            }

            points.Push(new SystemUsagePoint(last, SystemUsageRates.Since(first, last), maxDelay));
        }

        return points;
    }
}
