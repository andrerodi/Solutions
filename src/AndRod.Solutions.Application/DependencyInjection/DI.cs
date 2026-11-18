using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Application.DataTargets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AndRod.Solutions.Application.DependencyInjection;

public static class DI
{
    /// <summary>
    /// Adds the application services. Protocol projects (e.g. OPC UA, MQTT) register the
    /// <see cref="IDataSourceConnectorFactory"/> and <see cref="IDataTargetPublisherFactory"/> implementations.
    /// </summary>
    public static IServiceCollection AddApplicationServices(this IServiceCollection services)
    {
        services.TryAddSingleton<DataSourceConnectorProvider>();
        services.TryAddSingleton<DataTargetPublisherProvider>();

        return services;
    }
}
