using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace AndRod.Solutions.Base.Telemetry;

/// <summary>
/// The conventions all meters of this app follow, so their instruments are tagged and bucketed the same way.
/// </summary>
public static class MetricConventions
{
    /// <summary>Why an operation failed; the OpenTelemetry semantic convention <c>error.type</c>.</summary>
    public const string TAG_ERROR_TYPE = "error.type";

    /// <summary>Bucket boundaries in seconds; the SDK's default buckets are meant for milliseconds.</summary>
    public static readonly InstrumentAdvice<double> DurationAdvice = new()
    {
        HistogramBucketBoundaries = [0.001, 0.0025, 0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10, 30, 60],
    };

    /// <summary>The <see cref="TAG_ERROR_TYPE"/> of an exception: its full type name.</summary>
    public static string ErrorType(Exception error) => error.GetType().FullName ?? error.GetType().Name;

    /// <summary>
    /// Records <paramref name="duration"/> in seconds, tagged with <paramref name="tag"/> and, if the operation
    /// failed, with <see cref="TAG_ERROR_TYPE"/>.
    /// </summary>
    /// <param name="errorType">Why the operation failed, or <c>null</c> if it succeeded.</param>
    public static void RecordSeconds(
        this Histogram<double> histogram,
        TimeSpan duration,
        KeyValuePair<string, object?> tag,
        string? errorType
    ) => histogram.Record(duration.TotalSeconds, Tags(tag, errorType));

    /// <summary>
    /// Adds <paramref name="delta"/>, tagged with <paramref name="tag"/> and, if the operation failed, with
    /// <see cref="TAG_ERROR_TYPE"/>.
    /// </summary>
    /// <param name="errorType">Why the operation failed, or <c>null</c> if it succeeded.</param>
    public static void AddWithErrorType(
        this Counter<long> counter,
        long delta,
        KeyValuePair<string, object?> tag,
        string? errorType
    ) => counter.Add(delta, Tags(tag, errorType));

    private static TagList Tags(KeyValuePair<string, object?> tag, string? errorType)
    {
        TagList tags = new() { tag };

        if (errorType is not null)
        {
            tags.Add(TAG_ERROR_TYPE, errorType);
        }

        return tags;
    }
}
