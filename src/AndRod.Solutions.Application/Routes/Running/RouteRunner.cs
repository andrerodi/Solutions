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
/// Runs every configured <see cref="Route"/>: reads its data source and publishes the values to its data targets.
/// </summary>
/// <remarks>
/// Reloads the routes every <see cref="RouteRunnerOptions.ReloadInterval"/>: new routes are started, deleted ones
/// stopped, and a route whose configuration, source or targets changed is restarted with the new settings.
/// </remarks>
public sealed class RouteRunner(
    IServiceScopeFactory scopeFactory,
    DataSourceConnectorProvider connectorProvider,
    DataTargetPublisherProvider publisherProvider,
    IOptions<RouteRunnerOptions> options,
    ILogger<RouteRunner> logger
) : BackgroundService
{
    private readonly RouteRunnerOptions _options = options.Value;
    private readonly Dictionary<RouteId, RouteRun> _runs = [];

    /// <summary>The routes running now, for tests.</summary>
    internal IReadOnlyCollection<RouteDefinition> Running => [.. _runs.Values.Select(r => r.Definition)];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(_options.ReloadInterval);

        try
        {
            do
            {
                try
                {
                    IReadOnlyList<RouteDefinition> definitions = await LoadAsync(stoppingToken);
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

    /// <summary>Loads every route with its source and targets. Routes whose references vanished meanwhile are skipped.</summary>
    private async Task<IReadOnlyList<RouteDefinition>> LoadAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        IAppDbContext db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();

        List<Route> routes = await db.Routes.AsNoTracking().ToListAsync(cancellationToken);

        DataSourceId[] sourceIds = [.. routes.Select(r => r.SourceId).Distinct()];
        DataTargetId[] targetIds = [.. routes.SelectMany(r => r.Targets).Select(t => t.TargetId).Distinct()];

        Dictionary<DataSourceId, DataSource> sources = await db
            .DataSources.AsNoTracking()
            .Where(s => sourceIds.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, cancellationToken);
        Dictionary<DataTargetId, DataTarget> targets = await db
            .DataTargets.AsNoTracking()
            .Where(t => targetIds.Contains(t.Id))
            .ToDictionaryAsync(t => t.Id, cancellationToken);

        List<RouteDefinition> definitions = new(routes.Count);

        foreach (Route route in routes)
        {
            if (
                sources.TryGetValue(route.SourceId, out DataSource? source)
                && route.Targets.All(t => targets.ContainsKey(t.TargetId))
            )
            {
                definitions.Add(
                    new RouteDefinition(route, source, [.. route.Targets.Select(t => targets[t.TargetId])])
                );
            }
        }

        return definitions;
    }

    /// <summary>
    /// Makes exactly <paramref name="definitions"/> run: starts new ones, stops missing ones and restarts changed ones.
    /// </summary>
    internal async Task ApplyAsync(IReadOnlyCollection<RouteDefinition> definitions)
    {
        Dictionary<RouteId, RouteDefinition> wanted = definitions.ToDictionary(d => d.Route.Id);
        List<Task> stopping = [];

        foreach ((RouteId id, RouteRun run) in _runs.ToList())
        {
            if (!wanted.TryGetValue(id, out RouteDefinition? definition) || definition.Revision != run.Revision)
            {
                _runs.Remove(id);
                stopping.Add(run.StopAsync());
                logger.LogInformation(
                    definition is null
                        ? "Stopping route {RouteName}."
                        : "Stopping route {RouteName} to apply its new configuration.",
                    run.Definition.Route.Name
                );
            }
        }

        // Stopped first, so a restarted route never runs twice at the same time.
        await Task.WhenAll(stopping);

        foreach (RouteDefinition definition in wanted.Values)
        {
            if (!_runs.ContainsKey(definition.Route.Id))
            {
                logger.LogInformation("Starting route {RouteName}.", definition.Route.Name);
                _runs.Add(
                    definition.Route.Id,
                    RouteRun.Start(definition, connectorProvider, publisherProvider, _options, logger)
                );
            }
        }
    }
}
