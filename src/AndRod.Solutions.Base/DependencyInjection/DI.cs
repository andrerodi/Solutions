using AndRod.Solutions.Base.Domain.Entities;
using AndRod.Solutions.Base.Domain.ValueObjects;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;

namespace AndRod.Solutions.Base.DependencyInjection;

public static class DI
{
    /// <summary>
    /// Adds the base services and validators to the dependency injection container.
    /// </summary>
    /// <param name="services">The IServiceCollection to which the services and validators will be added.</param>
    /// <returns>The updated IServiceCollection.</returns>
    public static IServiceCollection AddBase(this IServiceCollection services)
    {
        // Add validators from the assembly containing the EntityValidator
        services.AddValidatorsFromAssemblyContaining<EntityValidator>(includeInternalTypes: true);

        // Add the Argon2 password hasher as a singleton service
        services.AddSingleton<IPasswordHasher, Argon2PasswordHasher>();

        return services;
    }
}
