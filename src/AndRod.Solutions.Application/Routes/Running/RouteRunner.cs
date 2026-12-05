using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Application.DataTargets;
using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.Routes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AndRod.Solutions.Application.Routes.Running;

/// <summary>
/// Runs every data source that is in a <see cref="Route"/>: reads it once and publishes the values to the data
/// targets of all its routes.
/// </summary>
/// <remarks>
/// Reloads the routes every <see cref="RouteRunnerOptions.ReloadInterval"/>: new sources are started, unused ones
/// stopped, and a source whose own settings changed is reconnected. A change to the targets of a source starts, stops
/// or reconnects only the publishers concerned; the source stays connected.
/// </remarks>
public sealed class RouteRunner(
    IServiceScopeFactory scopeFactory,
    DataSourceConnectorProvider connectorProvider,
    DataTargetPublisherProvider publisherProvider,
    RouteMetrics metrics,
    IOptions<RouteRunnerOptions> options,
    ILogger<RouteRunner> logger
) : BackgroundService
{
    private readonly RouteRunnerOptions _options = options.Value;
    private readonly Dictionary<DataSourceId, SourceRun> _runs = [];

    /// <summary>The data sources running now, for tests.</summary>
    internal IReadOnlyCollection<SourceDefinition> Running => [.. _runs.Values.Select(r => r.Definition)];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(_options.ReloadInterval);

        try
        {
            do
            {
                try
                {
                    IReadOnlyList<SourceDefinition> definitions = await LoadAsync(stoppingToken);
                    await ApplyAsync(definitions);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    // E.g. the database is unavailable: keep the routes running as they are and try again.
                    logger.LogError(ex, "Could not reload the routes.");
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host is stopping.
        }
        finally
        {
            await ApplyAsync([]);
        }
    }

    /// <summary>Loads every data source that is in a route, with the targets of its routes. Routes whose references vanished meanwhile are skipped.</summary>
    private async Task<IReadOnlyList<SourceDefinition>> LoadAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        IAppDbContext db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();

        List<Route> routes = await db.Routes.AsNoTracking().ToListAsync(cancellationToken);

        DataSourceId[] sourceIds = [.. routes.SelectMany(r => r.Sources).Select(s => s.SourceId).Distinct()];
        DataTargetId[] targetIds = [.. routes.SelectMany(r => r.Targets).Select(t => t.TargetId).Distinct()];

        Dictionary<DataSourceId, DataSource> sources = await db
            .DataSources.AsNoTracking()
            .Where(s => sourceIds.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, cancellationToken);
        Dictionary<DataTargetId, DataTarget> targets = await db
            .DataTargets.AsNoTracking()
            .Where(t => targetIds.Contains(t.Id))
            .ToDictionaryAsync(t => t.Id, cancellationToken);

        return SourceDefinition.Group(routes, sources, targets);
    }

    /// <summary>
    /// Makes exactly <paramref name="definitions"/> run: starts new sources, stops missing ones, reconnects those
    /// whose settings changed, and updates the targets of the others.
    /// </summary>
    internal async Task ApplyAsync(IReadOnlyCollection<SourceDefinition> definitions)
    {
        Dictionary<DataSourceId, SourceDefinition> wanted = definitions.ToDictionary(d => d.Source.Id);
        List<Task> stopping = [];
        List<Task> updating = [];

        foreach ((DataSourceId id, SourceRun run) in _runs.ToList())
        {
            if (
                !wanted.TryGetValue(id, out SourceDefinition? definition)
                || definition.Source.Version != run.SourceVersion
            )
            {
                _runs.Remove(id);
                stopping.Add(run.StopAsync());
                logger.LogInformation(
                    definition is null
                        ? "Stopping data source {SourceName}."
                        : "Stopping data source {SourceName} to apply its new configuration.",
                    run.Definition.Source.Name
                );
            }
            else
            {
                // Keeps the route names in the logs current.
                run.Definition = definition;
                updating.Add(run.UpdateTargetsAsync(definition.Targets));
            }
        }

        // Stopped first, so a restarted source never runs twice at the same time.
        await Task.WhenAll([.. stopping, .. updating]);

        foreach (SourceDefinition definition in wanted.Values)
        {
            if (!_runs.ContainsKey(definition.Source.Id))
            {
                logger.LogInformation(
                    "Starting data source {SourceName} (routes {RouteNames}).",
                    definition.Source.Name,
                    string.Join(", ", definition.RouteNames)
                );
                _runs.Add(
                    definition.Source.Id,
                    SourceRun.Start(definition, connectorProvider, publisherProvider, metrics, _options, logger)
                );
            }
        }
    }
}
