namespace AndRod.Solutions.Application.Health;

/// <summary>
/// Settings of the <see cref="PartnerHealthMonitor"/>, bound from the <see cref="SECTION_NAME"/> configuration section.
/// </summary>
public sealed class PartnerHealthOptions
{
    public const string SECTION_NAME = "PartnerHealth";

    /// <summary>How often every data source and data target is checked.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long one check, including connecting, may take before the partner counts as unavailable. Opening an
    /// OPC UA session loads the server's data types, which can take a few seconds on large servers.
    /// </summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>How many partners are checked at the same time.</summary>
    public int MaxConcurrentChecks { get; set; } = 4;
}
