using AndRod.Solutions.Domain.DataSources.S7Plus;

namespace AndRod.Solutions.Infrastructure.S7Plus.Polling;

/// <summary>
/// Identifies which data sources can share one poller, and so one PLC connection: the same PLC, reached with the same
/// security mode and logged in with the same credentials.
/// </summary>
/// <remarks>
/// The password is part of the key because a connection is legitimated with exactly one password; the pool needs the
/// plain text to open the connection. <see cref="ToString"/> leaves it out, so the key can be logged.
/// </remarks>
internal sealed record S7PlusPlcKey(string Host, S7PlusSecurityMode SecurityMode, string UserName, string Password)
{
    /// <summary>The key of the PLC and login described by <paramref name="configuration"/>.</summary>
    public static S7PlusPlcKey From(S7PlusDataSourceConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        // Host names are not case-sensitive; IP addresses have no case.
        return new S7PlusPlcKey(
            configuration.Host.Trim().ToLowerInvariant(),
            configuration.SecurityMode,
            configuration.UserName,
            configuration.Password.Value
        );
    }

    /// <summary>Never contains the password, so the key can be logged.</summary>
    public override string ToString()
    {
        string user = UserName.Length == 0 ? "no user" : UserName;

        return $"{user}@{Host} ({SecurityMode})";
    }
}
