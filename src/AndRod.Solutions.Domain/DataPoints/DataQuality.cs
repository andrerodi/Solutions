namespace AndRod.Solutions.Domain.DataPoints;

/// <summary>
/// Whether a data point's value can be trusted. Each connector maps its protocol's own
/// status (e.g. an OPC UA <c>StatusCode</c>) onto these three states.
/// </summary>
/// <remarks>Ordered from best to worst, so a lower value is a better quality.</remarks>
public enum DataQuality
{
    /// <summary>The value is reliable.</summary>
    Good = 0,

    /// <summary>The value may be inaccurate, e.g. a stale or substituted value.</summary>
    Uncertain = 1,

    /// <summary>The value is not usable, e.g. the sensor or connection failed.</summary>
    Bad = 2,
}
