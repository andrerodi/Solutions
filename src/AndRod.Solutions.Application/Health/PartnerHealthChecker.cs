using System.Collections.Concurrent;
using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Application.DataTargets;
using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataTargets;
using Ardalis.Result;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AndRod.Solutions.Application.Health;

/// <summary>
/// Checks whether every configured <see cref="DataSource"/> and <see cref="DataTarget"/> is available, and keeps the
/// latest result of each for the UI and the <c>/health</c> endpoint.
/// </summary>
/// <remarks>
/// Each check opens a connection of its own, asks the partner over it (see
/// <see cref="IDataSourceConnector.CheckHealthAsync"/>) and closes it again, so it also covers partners no route
/// uses yet, and checks the login, not only that the host answers. OPC UA sessions are shared, so checking a source
/// whose server a running route reads from reuses that route's session instead of opening another one.
/// </remarks>
public sealed class PartnerHealthChecker(
    IServiceScopeFactory scopeFactory,
    DataSourceConnectorProvider connectorProvider,
    DataTargetPublisherProvider publisherProvider,
    TimeProvider timeProvider,
    IOptions<PartnerHealthOptions> options,
    ILogger<PartnerHealthChecker> logger
)
{
    private readonly PartnerHealthOptions _options = options.Value;
    private readonly ConcurrentDictionary<(PartnerKind Kind, Guid Id), PartnerHealth> _current = new();
    private readonly Lock _roundLock = new();
    private Task? _round;
    private DateTimeOffset? _lastCheckedAt;

    /// <summary>
    /// Raised after a round of checks has finished. May be raised on any thread; handlers must not block.
    /// </summary>
    public event Action? Changed;

    /// <summary>The latest result of every partner that existed during the last round, in no particular order.</summary>
    public IReadOnlyCollection<PartnerHealth> Current => [.. _current.Values];

    /// <summary>When the last round of checks finished, or <c>null</c> before the first one.</summary>
    public DateTimeOffset? LastCheckedAt
    {
        get
        {
            lock (_roundLock)
            {
                return _lastCheckedAt;
            }
        }
    }

    /// <summary>Whether a round of checks is running now.</summary>
    public bool IsChecking
    {
        get
        {
            lock (_roundLock)
            {
                return _round is { IsCompleted: false };
            }
        }
    }

    /// <summary>The latest result of one partner, or <c>null</c> if it was not checked yet (e.g. it was just created).</summary>
    public PartnerHealth? Find(PartnerKind kind, Guid id) => _current.GetValueOrDefault((kind, id));

    /// <summary>
    /// Checks every data source and data target in the database. If a round is already running, waits for that
    /// one instead of starting another.
    /// </summary>
    public Task CheckAllAsync(CancellationToken cancellationToken = default)
    {
        Task round;

        lock (_roundLock)
        {
            if (_round is null || _round.IsCompleted)
            {
                // Not cancelled by the caller: another caller may be waiting for the same round. Bounded by Timeout.
                _round = Task.Run(() => RunRoundAsync(CancellationToken.None), CancellationToken.None);
            }

            round = _round;
        }

        return round.WaitAsync(cancellationToken);
    }

    private async Task RunRoundAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        IAppDbContext db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();

        List<DataSource> sources = await db.DataSources.AsNoTracking().ToListAsync(cancellationToken);
        List<DataTarget> targets = await db.DataTargets.AsNoTracking().ToListAsync(cancellationToken);

        await CheckAsync(sources, targets, cancellationToken);
    }

    /// <summary>
    /// Checks exactly the given partners and forgets the results of all others, e.g. deleted ones.
    /// </summary>
    internal async Task CheckAsync(
        IReadOnlyCollection<DataSource> sources,
        IReadOnlyCollection<DataTarget> targets,
        CancellationToken cancellationToken
    )
    {
        IEnumerable<Func<CancellationToken, Task<PartnerHealth>>> checks =
        [
            .. sources.Select(s => (Func<CancellationToken, Task<PartnerHealth>>)(ct => CheckSourceAsync(s, ct))),
            .. targets.Select(t => (Func<CancellationToken, Task<PartnerHealth>>)(ct => CheckTargetAsync(t, ct))),
        ];

        await Parallel.ForEachAsync(
            checks,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = _options.MaxConcurrentChecks,
                CancellationToken = cancellationToken,
            },
            async (check, ct) => Store(await check(ct))
        );

        HashSet<(PartnerKind, Guid)> existing =
        [
            .. sources.Select(s => (PartnerKind.DataSource, s.Id.Value)),
            .. targets.Select(t => (PartnerKind.DataTarget, t.Id.Value)),
        ];

        foreach ((PartnerKind, Guid) key in _current.Keys.Where(k => !existing.Contains(k)))
        {
            _current.TryRemove(key, out _);
        }

        lock (_roundLock)
        {
            _lastCheckedAt = timeProvider.GetUtcNow();
        }

        Changed?.Invoke();
    }

    private Task<PartnerHealth> CheckSourceAsync(DataSource source, CancellationToken cancellationToken) =>
        CheckPartnerAsync(
            PartnerKind.DataSource,
            source.Id.Value,
            source.Name,
            connectorProvider.Create(source),
            (connector, ct) => connector.ConnectAsync(ct),
            (connector, ct) => connector.CheckHealthAsync(ct),
            cancellationToken
        );

    private Task<PartnerHealth> CheckTargetAsync(DataTarget target, CancellationToken cancellationToken) =>
        CheckPartnerAsync(
            PartnerKind.DataTarget,
            target.Id.Value,
            target.Name,
            publisherProvider.Create(target),
            (publisher, ct) => publisher.ConnectAsync(ct),
            (publisher, ct) => publisher.CheckHealthAsync(ct),
            cancellationToken
        );

    /// <summary>
    /// Connects the freshly <paramref name="created"/> connector or publisher, asks the partner and disposes it again.
    /// </summary>
    private async Task<PartnerHealth> CheckPartnerAsync<TClient>(
        PartnerKind kind,
        Guid id,
        string name,
        Result<TClient> created,
        Func<TClient, CancellationToken, Task<Result>> connect,
        Func<TClient, CancellationToken, Task<HealthCheckResult>> check,
        CancellationToken cancellationToken
    )
        where TClient : IAsyncDisposable
    {
        long started = timeProvider.GetTimestamp();
        HealthCheckResult result;

        if (created.IsSuccess)
        {
            await using TClient client = created.Value;
            result = await ProbeAsync(client, connect, check, cancellationToken);
        }
        else
        {
            result = HealthCheckResult.Unhealthy(string.Join(" ", created.Errors));
        }

        return new PartnerHealth(
            kind,
            id,
            name,
            result.Status,
            result.Description,
            timeProvider.GetUtcNow(),
            timeProvider.GetElapsedTime(started)
        );
    }

    /// <summary>Connects and asks the partner, within <see cref="PartnerHealthOptions.Timeout"/>.</summary>
    private async Task<HealthCheckResult> ProbeAsync<TClient>(
        TClient client,
        Func<TClient, CancellationToken, Task<Result>> connect,
        Func<TClient, CancellationToken, Task<HealthCheckResult>> check,
        CancellationToken cancellationToken
    )
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.Timeout);

        try
        {
            Result connected = await connect(client, timeout.Token);

            return connected.IsSuccess
                ? await check(client, timeout.Token)
                : HealthCheckResult.Unhealthy(string.Join(" ", connected.Errors));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy($"No answer within {_options.Timeout.TotalSeconds:0.#} seconds.");
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // Connectors report failures as results; an exception is a bug, but still means unavailable.
            logger.LogError(ex, "Health check failed unexpectedly.");
            return HealthCheckResult.Unhealthy(ex.Message, ex);
        }
    }

    private void Store(PartnerHealth health)
    {
        PartnerHealth? previous = _current.GetValueOrDefault((health.Kind, health.Id));
        _current[(health.Kind, health.Id)] = health;

        if (previous?.Status == health.Status)
        {
            return;
        }

        // Logged on changes only, not on every round.
        string kind = health.Kind == PartnerKind.DataSource ? "Data source" : "Data target";

        if (health.Status == HealthStatus.Healthy)
        {
            logger.LogInformation("{Kind} {Name} is available.", kind, health.Name);
        }
        else
        {
            logger.LogWarning(
                "{Kind} {Name} is {Status}: {Description}",
                kind,
                health.Name,
                health.Status,
                health.Description
            );
        }
    }
}
