using AndRod.Solutions.Application.DataTargets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AndRod.Solutions.Infrastructure.Mqtt.DependencyInjection;

public static class DI
{
    /// <summary>
    /// Adds publishing to MQTT data targets. Requires logging to be registered (<c>AddLogging</c>). Metrics are
    /// recorded under the meter <c>AndRod.Solutions.Mqtt</c>.
    /// </summary>
    public static IServiceCollection AddMqttInfrastructure(this IServiceCollection services)
    {
        // Registers IMeterFactory unless the host already did; does nothing the second time.
        services.AddMetrics();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<MqttMetrics>();
        // TryAddEnumerable: other protocols add their own factory; calling this twice does not add a duplicate.
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IDataTargetPublisherFactory, MqttDataTargetPublisherFactory>()
        );

        return services;
    }
}
