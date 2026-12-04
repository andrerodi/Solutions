using AndRod.Solutions.Application.Health;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace AndRod.Solutions.Application.Tests.Health;

public sealed class RouteHealthTests
{
    public static TheoryData<HealthStatus?[], HealthStatus?[], HealthStatus?> CombinesSourcesAndTargetsRows =>
        new()
        {
            { [HealthStatus.Healthy], [HealthStatus.Healthy, HealthStatus.Healthy], HealthStatus.Healthy },
            { [HealthStatus.Healthy, HealthStatus.Unhealthy], [HealthStatus.Healthy], HealthStatus.Degraded },
            { [HealthStatus.Healthy], [HealthStatus.Unhealthy, HealthStatus.Healthy], HealthStatus.Degraded },
            { [HealthStatus.Unhealthy, HealthStatus.Unhealthy], [HealthStatus.Healthy], HealthStatus.Unhealthy },
            { [HealthStatus.Healthy], [HealthStatus.Unhealthy], HealthStatus.Unhealthy },
            { [HealthStatus.Healthy], [null], null },
            { [HealthStatus.Degraded], [null], HealthStatus.Degraded },
            { [HealthStatus.Unhealthy], [null], HealthStatus.Unhealthy },
        };

    [Theory]
    [MemberData(nameof(CombinesSourcesAndTargetsRows))]
    public void Of_CombinesSourcesAndTargets(
        HealthStatus?[] sources,
        HealthStatus?[] targets,
        HealthStatus? expected
    )
    {
        var result = RouteHealth.Of(sources, targets);

        Assert.Equal(expected, result);
    }
}
