using AndRod.Solutions.Domain.VariableEndpoints;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;

namespace AndRod.Solutions.Domain.DependencyInjection;

public static class DI
{
    public static IServiceCollection AddDomainServices(this IServiceCollection services)
    {
        // Add validators
        services.AddValidatorsFromAssemblyContaining<EndpointSourceValidator>(
            includeInternalTypes: true
        );

        return services;
    }
}