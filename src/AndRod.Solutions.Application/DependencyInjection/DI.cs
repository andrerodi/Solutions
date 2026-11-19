using AndRod.Solutions.Application.Behaviors;
using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Application.DataTargets;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AndRod.Solutions.Application.DependencyInjection;

public static class DI
{
    /// <summary>
    /// Adds the application services: the mediator with all command and query handlers, and the
    /// providers for connectors and publishers. Protocol projects (e.g. OPC UA, MQTT) register the
    /// <see cref="IDataSourceConnectorFactory"/> and <see cref="IDataTargetPublisherFactory"/> implementations;
    /// Infrastructure registers the <see cref="Persistence.IAppDbContext"/> the handlers use.
    /// </summary>
    public static IServiceCollection AddApplicationServices(this IServiceCollection services)
    {
        services.TryAddSingleton<DataSourceConnectorProvider>();
        services.TryAddSingleton<DataTargetPublisherProvider>();

        services.AddValidatorsFromAssemblyContaining<DataTargetPublisherProvider>(
            includeInternalTypes: true
        );

        // Read by the source generator at compile time, so the values must be literals.
        // Scoped: handlers use IAppDbContext, which is scoped to the request.
        services.AddMediator(options =>
        {
            options.ServiceLifetime = ServiceLifetime.Scoped;
            options.PipelineBehaviors = [typeof(ValidationBehavior<,>)];
        });

        return services;
    }
}