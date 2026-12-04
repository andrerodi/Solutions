using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace AndRod.Solutions.Application.Health;

/// <summary>Combines the health of a route's data sources and data targets into one route health.</summary>
public static class RouteHealth
{
    /// <summary>
    /// Healthy when everything is healthy; Unhealthy when all sources or all targets are unhealthy;
    /// Degraded when something is unhealthy or degraded; null (unknown) when nothing is known to be bad
    /// but something is unknown.
    /// </summary>
    /// <param name="sources">The health of each data source of the route; null means unknown.</param>
    /// <param name="targets">The health of each data target of the route; null means unknown.</param>
    public static HealthStatus? Of(IReadOnlyCollection<HealthStatus?> sources, IReadOnlyCollection<HealthStatus?> targets)
    {
        if (sources.All(IsUnhealthy) || targets.All(IsUnhealthy))
        {
            return HealthStatus.Unhealthy;
        }

        if (sources.Concat(targets).Any(status => status is HealthStatus.Unhealthy or HealthStatus.Degraded))
        {
            return HealthStatus.Degraded;
        }

        if (sources.Concat(targets).Any(status => status is null))
        {
            return null;
        }

        return HealthStatus.Healthy;
    }

    private static bool IsUnhealthy(HealthStatus? status) => status == HealthStatus.Unhealthy;
}
