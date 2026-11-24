using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace AndRod.Solutions.Application.Health;

/// <summary>
/// Reports the latest results of the <see cref="PartnerHealthChecker"/> to ASP.NET Core health checks, without
/// checking again, so polling <c>/health</c> does not open connections to the partners.
/// </summary>
/// <remarks>
/// A partner that is unavailable makes this check <see cref="HealthStatus.Degraded"/>, not
/// <see cref="HealthStatus.Unhealthy"/>: the app itself still works, and restarting it would not bring the
/// partner back.
/// </remarks>
public sealed class PartnersHealthCheck(PartnerHealthChecker checker) : IHealthCheck
{
    public const string NAME = "partners";

    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default
    )
    {
        IReadOnlyCollection<PartnerHealth> partners = checker.Current;
        Dictionary<string, object> data = partners
            .OrderBy(p => p.Kind)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                p => $"{(p.Kind == PartnerKind.DataSource ? "source" : "target")}:{p.Id}",
                p =>
                    (object)
                        new
                        {
                            kind = p.Kind.ToString(),
                            name = p.Name,
                            status = p.Status.ToString(),
                            description = p.Description,
                            checkedAt = p.CheckedAt,
                        }
            );

        if (checker.LastCheckedAt is null)
        {
            return Task.FromResult(HealthCheckResult.Healthy("Not checked yet.", data));
        }

        int unavailable = partners.Count(p => p.Status != HealthStatus.Healthy);

        return Task.FromResult(
            unavailable == 0
                ? HealthCheckResult.Healthy($"All {partners.Count} data sources and targets are available.", data)
                : HealthCheckResult.Degraded(
                    $"{unavailable} of {partners.Count} data sources and targets are not fully available.",
                    data: data
                )
        );
    }
}
