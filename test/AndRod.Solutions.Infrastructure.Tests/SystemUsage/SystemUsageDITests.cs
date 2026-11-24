using AndRod.Solutions.Infrastructure.DependencyInjection;
using AndRod.Solutions.Infrastructure.SystemUsage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace AndRod.Solutions.Infrastructure.Tests.SystemUsage;

public sealed class SystemUsageDITests
{
    [Fact]
    public void AddSystemUsage_RunsTheSamplerAsTheSingletonThePageReads()
    {
        using ServiceProvider services = new ServiceCollection().AddMetrics().AddSystemUsage().BuildServiceProvider();

        SystemUsageSampler sampler = services.GetRequiredService<SystemUsageSampler>();

        Assert.Contains(sampler, services.GetServices<IHostedService>());
        Assert.Contains(services.GetServices<IHostedService>(), s => s is ThreadPoolProbe);
    }

    [Fact]
    public void AddSystemUsage_WithAHistoryShorterThanOneSample_FailsValidation()
    {
        using ServiceProvider services = new ServiceCollection()
            .AddSystemUsage(o =>
            {
                o.SampleInterval = TimeSpan.FromMinutes(1);
                o.History = TimeSpan.FromSeconds(5);
            })
            .BuildServiceProvider();

        Assert.Throws<OptionsValidationException>(() =>
            services.GetRequiredService<IOptions<SystemUsageOptions>>().Value
        );
    }
}
