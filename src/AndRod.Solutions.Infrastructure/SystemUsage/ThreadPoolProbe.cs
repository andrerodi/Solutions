using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace AndRod.Solutions.Infrastructure.SystemUsage;

/// <summary>
/// Queues a work item every <see cref="SystemUsageOptions.ProbeInterval"/> and records how long it waited before a
/// thread pool thread ran it.
/// </summary>
/// <remarks>
/// Near zero when healthy. Long waits mean thread pool starvation (e.g. blocking calls on pool threads): every
/// poll, subscription callback and publish waits as long, which the queue length alone does not show.
/// </remarks>
public sealed class ThreadPoolProbe(SystemMetrics metrics, IOptions<SystemUsageOptions> options) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(options.Value.ProbeInterval);

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                long queuedAt = Stopwatch.GetTimestamp();
                // Global queue, like most work: a local queue would be run by this same thread when it awaits.
                ThreadPool.UnsafeQueueUserWorkItem(
                    static state => state.metrics.RecordDispatchDelay(Stopwatch.GetElapsedTime(state.queuedAt)),
                    (metrics, queuedAt),
                    preferLocal: false
                );
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host is stopping.
        }
    }
}
