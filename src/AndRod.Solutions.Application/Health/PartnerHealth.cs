using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace AndRod.Solutions.Application.Health;

/// <summary>Whether a partner is a data source or a data target.</summary>
public enum PartnerKind
{
    DataSource,
    DataTarget,
}

/// <summary>The result of the latest health check of one data source or data target.</summary>
/// <param name="Kind">Whether <paramref name="Id"/> is a data source or a data target id.</param>
/// <param name="Id">The value of the <c>DataSourceId</c> or <c>DataTargetId</c>.</param>
/// <param name="Name">The name of the partner when it was checked.</param>
/// <param name="Status">Whether the partner answered and works normally.</param>
/// <param name="Description">What was found, e.g. why the partner is unavailable.</param>
/// <param name="CheckedAt">When the check finished.</param>
/// <param name="Duration">How long the check took, including connecting.</param>
public sealed record PartnerHealth(
    PartnerKind Kind,
    Guid Id,
    string Name,
    HealthStatus Status,
    string? Description,
    DateTimeOffset CheckedAt,
    TimeSpan Duration
);
