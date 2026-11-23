using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AndRod.Solutions.Application.Health;

/// <summary>
/// Checks every data source and data target with the <see cref="PartnerHealthChecker"/> on startup and then every
/// <see cref="PartnerHealthOptions.Interval"/>.
/// </summary>
public sealed class PartnerHealthMonitor(
    PartnerHealthChecker checker,
    IOptions<PartnerHealthOptions> options,
    ILogger<PartnerHealthMonitor> logger
) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(options.Value.Interval);

        try
        {
            do
            {
                try
                {
                    await checker.CheckAllAsync(stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    // E.g. the database is unavailable: keep the last results and try again.
                    logger.LogError(ex, "Could not check the health of the data sources and data targets.");
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host is stopping.
        }
    }
}
