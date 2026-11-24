using System.Diagnostics.Metrics;
using AndRod.Solutions.Infrastructure.SystemUsage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace AndRod.Solutions.Infrastructure.Tests.SystemUsage;

public sealed class ThreadPoolProbeTests : IDisposable
{
    private readonly ServiceProvider _services = new ServiceCollection().AddMetrics().BuildServiceProvider();

    public void Dispose() => _services.Dispose();

    [Fact]
    public async Task Running_RecordsHowLongWorkItemsWaited()
    {
        IMeterFactory meterFactory = _services.GetRequiredService<IMeterFactory>();
        IOptions<SystemUsageOptions> options = Options.Create(
            new SystemUsageOptions { ProbeInterval = TimeSpan.FromMilliseconds(10) }
        );
        SystemMetrics metrics = new(meterFactory, Substitute.For<IMachineStats>(), options);
        using MetricCollector<double> delay = new(
            meterFactory,
            SystemMetrics.METER_NAME,
            "androd.thread_pool.dispatch_delay"
        );
        using ThreadPoolProbe probe = new(metrics, options);

        await probe.StartAsync(TestContext.Current.CancellationToken);
        await delay.WaitForMeasurementsAsync(3, TimeSpan.FromSeconds(10));
        await probe.StopAsync(TestContext.Current.CancellationToken);

        Assert.All(delay.GetMeasurementSnapshot(), m => Assert.InRange(m.Value, 0, 10));
    }
}
