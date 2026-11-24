namespace AndRod.Solutions.Domain.DataSources.S7Plus;

/// <summary>How the S7comm-Plus connection to the PLC is secured and authenticated.</summary>
public enum S7PlusSecurityMode
{
    /// <summary>Negotiate the strongest mode the PLC supports.</summary>
    Auto,

    /// <summary>TLS (newer firmware).</summary>
    Tls,

    /// <summary>Legacy challenge/response authentication (older firmware).</summary>
    LegacyChallenge,
}
