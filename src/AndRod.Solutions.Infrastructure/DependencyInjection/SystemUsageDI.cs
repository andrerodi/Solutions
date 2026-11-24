using AndRod.Solutions.Infrastructure.SystemUsage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace AndRod.Solutions.Infrastructure.DependencyInjection;

public static class SystemUsageDI
{
    /// <summary>
    /// Adds the <see cref="SystemMetrics"/> of the machine and this process, the <see cref="ThreadPoolProbe"/>, and the
    /// <see cref="SystemUsageSampler"/> that keeps their recent history for the health page. Requires
    /// <c>AddMetrics()</c> (done by the ASP.NET Core host) and a host that starts hosted services.
    /// </summary>
    public static IServiceCollection AddSystemUsage(
        this IServiceCollection services,
        Action<SystemUsageOptions>? configure = null
    )
    {
        services
            .AddOptions<SystemUsageOptions>()
            .Configure(o => configure?.Invoke(o))
            .Validate(o => o.SampleInterval > TimeSpan.Zero, "SystemUsage:SampleInterval must be positive.")
            .Validate(o => o.History >= o.SampleInterval, "SystemUsage:History must be at least one SampleInterval.")
            .Validate(o => o.ProbeInterval > TimeSpan.Zero, "SystemUsage:ProbeInterval must be positive.")
            .ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(MachineStats.ForCurrentOs());
        services.TryAddSingleton<SystemMetrics>();
        services.TryAddSingleton<SystemUsageSampler>();
        services.AddHostedService(sp => sp.GetRequiredService<SystemUsageSampler>());
        services.AddHostedService<ThreadPoolProbe>();

        return services;
    }
}
