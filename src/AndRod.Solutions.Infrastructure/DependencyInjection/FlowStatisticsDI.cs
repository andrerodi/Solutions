using AndRod.Solutions.Infrastructure.FlowStatistics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AndRod.Solutions.Infrastructure.DependencyInjection;

public static class FlowStatisticsDI
{
    /// <summary>
    /// Adds the <see cref="FlowCounter"/> that counts the data points of every source, route and target for the
    /// nodes page. Requires a host that starts hosted services, so it listens from the start.
    /// </summary>
    public static IServiceCollection AddFlowStatistics(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<FlowCounter>();
        services.AddHostedService(sp => sp.GetRequiredService<FlowCounter>());

        return services;
    }
}
