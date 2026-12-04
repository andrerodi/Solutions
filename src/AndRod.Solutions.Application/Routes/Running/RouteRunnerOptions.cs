namespace AndRod.Solutions.Application.Routes.Running;

/// <summary>
/// Settings of the <see cref="RouteRunner"/>, bound from the <see cref="SECTION_NAME"/> configuration section.
/// </summary>
public sealed class RouteRunnerOptions
{
    public const string SECTION_NAME = "RouteRunner";

    /// <summary>How often the routes are reloaded from the database to pick up created, changed and deleted ones.</summary>
    public TimeSpan ReloadInterval { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>The first wait before connecting to a source or target again; doubles up to <see cref="MaxRetryDelay"/>.</summary>
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>The longest wait between two connection attempts.</summary>
    public TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How many values are held per target of a data source while it is unreachable or slower than the source.
    /// When full, the oldest value is dropped.
    /// </summary>
    public int BufferCapacity { get; set; } = 10_000;

    /// <summary>The most values handed to one <c>PublishAsync</c> call.</summary>
    public int MaxBatchSize { get; set; } = 100;
}
