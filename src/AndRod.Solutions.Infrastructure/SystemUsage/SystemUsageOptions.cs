namespace AndRod.Solutions.Infrastructure.SystemUsage;

/// <summary>What <see cref="SystemMetrics"/> measures and how much history <see cref="SystemUsageSampler"/> keeps.</summary>
public sealed class SystemUsageOptions
{
    public const string SECTION_NAME = "SystemUsage";

    /// <summary>
    /// The SQLite database file, for <c>androd.database.size</c>; its volume is the one <c>system.filesystem.*</c>
    /// reports. Without it, no database size is reported and the volume is the one of the application.
    /// </summary>
    public string? DatabasePath { get; set; }

    /// <summary>How often the health page's history takes a sample.</summary>
    public TimeSpan SampleInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>How far back the health page's history goes; kept in memory, so lost on restart.</summary>
    public TimeSpan History { get; set; } = TimeSpan.FromHours(1);

    /// <summary>How often the thread pool probe measures how long a work item waits to run.</summary>
    public TimeSpan ProbeInterval { get; set; } = TimeSpan.FromSeconds(1);
}
