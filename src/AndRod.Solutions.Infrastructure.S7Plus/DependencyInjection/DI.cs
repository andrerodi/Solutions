using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Application.DataSources.S7Plus;
using AndRod.Solutions.Infrastructure.S7Plus.Polling;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AndRod.Solutions.Infrastructure.S7Plus.DependencyInjection;

public static class DI
{
    /// <summary>
    /// Adds reading from S7comm-Plus (Siemens S7-1200/1500) data sources. Requires logging to be registered
    /// (<c>AddLogging</c>). Metrics are recorded under the meter <c>AndRod.Solutions.S7Plus</c>.
    /// </summary>
    public static IServiceCollection AddS7PlusInfrastructure(this IServiceCollection services)
    {
        // Registers IMeterFactory unless the host already did; does nothing the second time.
        services.AddMetrics();
        services.TryAddSingleton<S7PlusMetrics>();
        services.TryAddSingleton(TimeProvider.System);
        // Singleton: one pool for all connectors, so data sources of the same PLC share one connection and poller.
        services.TryAddSingleton<S7PlusPollerPool>();
        // Singleton: it only borrows the pool's pollers.
        services.TryAddSingleton<IS7PlusPollBudgetCheck, S7PlusPollBudgetCheck>();
        // TryAddEnumerable: other protocols add their own factory; calling this twice does not add a duplicate.
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IDataSourceConnectorFactory, S7PlusDataSourceConnectorFactory>()
        );

        return services;
    }
}
