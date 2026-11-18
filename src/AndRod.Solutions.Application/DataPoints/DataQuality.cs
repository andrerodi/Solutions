namespace AndRod.Solutions.Application.DataPoints;

/// <summary>
/// Whether a <see cref="DataPoint"/> value can be trusted. Each connector maps its protocol's own
/// status (e.g. an OPC UA <c>StatusCode</c>) onto these three states.
/// </summary>
public enum DataQuality
{
    /// <summary>The value is reliable.</summary>
    Good,

    /// <summary>The value may be inaccurate, e.g. a stale or substituted value.</summary>
    Uncertain,

    /// <summary>The value is not usable, e.g. the sensor or connection failed.</summary>
    Bad,
}
