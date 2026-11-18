using AndRod.Solutions.Application.DataTargets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AndRod.Solutions.Infrastructure.Mqtt.DependencyInjection;

public static class DI
{
    /// <summary>Adds publishing to MQTT data targets. Requires logging to be registered (<c>AddLogging</c>).</summary>
    public static IServiceCollection AddMqttInfrastructure(this IServiceCollection services)
    {
        // TryAddEnumerable: other protocols add their own factory; calling this twice does not add a duplicate.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDataTargetPublisherFactory, MqttDataTargetPublisherFactory>());

        return services;
    }
}
