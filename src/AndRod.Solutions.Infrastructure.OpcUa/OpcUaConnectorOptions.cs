namespace AndRod.Solutions.Infrastructure.OpcUa;

/// <summary>
/// Settings of the OPC UA connectors, bound from the <see cref="SECTION_NAME"/> configuration section (next to the
/// OPC UA application settings).
/// </summary>
public sealed class OpcUaConnectorOptions
{
    public const string SECTION_NAME = "OpcUa";

    /// <summary>
    /// How long a login the server rejected is not tried again with the same credentials, so the server does not
    /// lock the account out. A data source with changed credentials connects at once.
    /// </summary>
    /// <remarks>
    /// While the login keeps failing, a server sees about one failed login per delay (up to four after a lost
    /// connection). The default of 2 minutes stays below common lockout thresholds, such as 10 failed logins in
    /// 10 minutes, and still reconnects soon after the password was corrected on the server.
    /// </remarks>
    public TimeSpan LoginRetryDelay { get; set; } = TimeSpan.FromMinutes(2);
}
