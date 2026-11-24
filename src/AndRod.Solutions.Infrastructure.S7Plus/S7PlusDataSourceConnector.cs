using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using AndRod.Solutions.Application.Connections;
using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Domain.DataPoints;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.S7Plus;
using AndRod.Solutions.Infrastructure.S7Plus.Health;
using AndRod.Solutions.Infrastructure.S7Plus.Plc;
using AndRod.Solutions.Infrastructure.S7Plus.Polling;
using AndRod.Solutions.Infrastructure.S7Plus.Values;
using Ardalis.Result;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;

namespace AndRod.Solutions.Infrastructure.S7Plus;

/// <summary>Reads the variables of an <see cref="S7PlusDataSource"/> from a Siemens S7-1200/1500 PLC.</summary>
/// <remarks>
/// The poller comes from <see cref="S7PlusPollerPool"/>, so all data sources of the same PLC and login share one
/// connection and one poll loop; <see cref="DisconnectAsync"/> only stops it if no other data source still uses it.
/// A connector that only checks health (the partner health check) joins the poller without subscribing, so it adds no
/// reads. Every access to the PLC from here goes through <see cref="S7PlusPoller.WithPlcAsync{T}"/>.
/// </remarks>
internal sealed class S7PlusDataSourceConnector : IDataSourceConnector
{
    /// <summary>
    /// How long <see cref="CheckHealthAsync"/> waits for the PLC to report whether it is in RUN, once nothing else uses it.
    /// </summary>
    internal static readonly TimeSpan HealthCheckTimeout = TimeSpan.FromSeconds(5);

    /// <summary>The most nodes <see cref="BrowseAsync"/> returns.</summary>
    internal const int BROWSE_MAX_NODES = 100_000;

    /// <summary>The most bad tags a health description names.</summary>
    private const int MAX_NAMED_LEAVES = 10;

    private readonly S7PlusPollerPool _pool;
    private readonly S7PlusDataSource _source;
    private readonly TimeProvider _time;
    private readonly ILogger<S7PlusDataSourceConnector> _logger;

    /// <summary>Serializes connect and disconnect.</summary>
    private readonly SemaphoreSlim _connectionGate = new(1, 1);

    /// <summary>Guards <see cref="_subscriptions"/>.</summary>
    private readonly Lock _subscriptionLock = new();
    private readonly HashSet<PollSubscription> _subscriptions = [];

    private SharedSessionPool<S7PlusPlcKey, S7PlusPoller>.Lease? _lease;

    public S7PlusDataSourceConnector(
        S7PlusPollerPool pool,
        S7PlusDataSource source,
        TimeProvider time,
        ILogger<S7PlusDataSourceConnector> logger
    )
    {
        ArgumentNullException.ThrowIfNull(pool);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);

        _pool = pool;
        _source = source;
        _time = time;
        _logger = logger;
    }

    public DataSourceId SourceId => _source.Id;

    public bool IsConnected => Volatile.Read(ref _lease) is not null;

    private string Host => _source.Configuration.Host;

    public async Task<Result> ConnectAsync(CancellationToken cancellationToken = default)
    {
        await _connectionGate.WaitAsync(cancellationToken);

        try
        {
            if (_lease is not null)
            {
                return Result.Success();
            }

            Volatile.Write(ref _lease, await _pool.AcquireAsync(_source.Configuration, cancellationToken));

            return Result.Success();
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Could not connect data source {SourceName} to PLC {Host}.", _source.Name, Host);

            return Result.Unavailable($"Could not connect to PLC '{Host}': {ex.Message}");
        }
        finally
        {
            _connectionGate.Release();
        }
    }

    /// <summary>Resolves the variables and reads them once, outside the poll schedule.</summary>
    public async Task<Result<IReadOnlyList<DataPoint>>> ReadAsync(CancellationToken cancellationToken = default)
    {
        S7PlusPoller? poller = Volatile.Read(ref _lease)?.Session;

        if (poller is null)
        {
            return Result.Unavailable($"Not connected to PLC '{Host}'.");
        }

        S7PlusDataSourceVariable[] variables = [.. _source.S7PlusVariableEndpoints];

        try
        {
            IReadOnlyList<DataPoint> dataPoints = await poller.WithPlcAsync(
                (plc, ct) => ReadOnceAsync(plc, variables, ct),
                cancellationToken
            );

            return Result.Success(dataPoints);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Could not read data source {SourceName} from PLC {Host}.", _source.Name, Host);

            return Result.Unavailable($"Could not read from PLC '{Host}': {ex.Message}");
        }
    }

    public async Task<Result<DataSourceBrowseResult>> BrowseAsync(CancellationToken cancellationToken = default)
    {
        S7PlusPoller? poller = Volatile.Read(ref _lease)?.Session;

        if (poller is null)
        {
            return Result.Unavailable($"Not connected to PLC '{Host}'.");
        }

        try
        {
            return await poller.WithPlcAsync((plc, ct) => plc.BrowseAsync(BROWSE_MAX_NODES, ct), cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Could not browse PLC {Host} of data source {SourceName}.", Host, _source.Name);

            return Result.Unavailable($"Could not browse PLC '{Host}': {ex.Message}");
        }
    }

    /// <summary>
    /// Joins the poller's schedule for this data source and yields a <see cref="DataPoint"/> whenever a variable's value
    /// or quality changes.
    /// </summary>
    /// <remarks>
    /// The enumeration ends when the connector disconnects; it throws (typically
    /// <see cref="S7PlusConnectionLostException"/>) when the poller broke, so the caller reconnects.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Not connected.</exception>
    public IAsyncEnumerable<DataPoint> SubscribeAsync(CancellationToken cancellationToken = default)
    {
        SharedSessionPool<S7PlusPlcKey, S7PlusPoller>.Lease lease = Volatile.Read(ref _lease)
            ?? throw new InvalidOperationException($"Not connected to PLC '{Host}'.");

        return ReadUpdatesAsync(lease, cancellationToken);
    }

    /// <summary>
    /// Checks whether the CPU is in RUN (as the poll loop read it lately, else by asking the PLC), then reports how this
    /// data source's reads keep up with its intervals.
    /// </summary>
    public async Task<HealthCheckResult> CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        S7PlusPoller? poller = Volatile.Read(ref _lease)?.Session;

        if (poller is null)
        {
            return HealthCheckResult.Unhealthy($"Not connected to PLC '{Host}'.");
        }

        if (poller.IsBroken)
        {
            return HealthCheckResult.Unhealthy($"Polling PLC '{Host}' stopped; reconnecting.");
        }

        if (poller.IsConnectionDown)
        {
            return HealthCheckResult.Unhealthy($"Not connected to PLC '{Host}'; reconnecting.");
        }

        bool running;

        try
        {
            // Usually the state the poll loop read lately; else asked once the PLC is free, the timeout starting then.
            running = await poller.IsPlcRunningAsync(HealthCheckTimeout, cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy(
                $"PLC '{Host}' does not answer within {HealthCheckTimeout.TotalSeconds:0} seconds."
            );
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy($"PLC '{Host}' does not answer: {ex.Message}", ex);
        }

        if (!running)
        {
            return HealthCheckResult.Degraded($"PLC '{Host}' is not in RUN.");
        }

        return ReadHealth(poller.TimingOf(SourceId));
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        await _connectionGate.WaitAsync(cancellationToken);

        try
        {
            SharedSessionPool<S7PlusPlcKey, S7PlusPoller>.Lease? lease = Interlocked.Exchange(ref _lease, null);
            PollSubscription[] subscriptions;

            lock (_subscriptionLock)
            {
                subscriptions = [.. _subscriptions];
                _subscriptions.Clear();
            }

            // Ends the enumerations: their channels complete.
            foreach (PollSubscription subscription in subscriptions)
            {
                await subscription.DisposeAsync();
            }

            if (lease is not null)
            {
                // Stops the poller only if this was the last data source using it.
                await lease.DisposeAsync();
            }
        }
        finally
        {
            _connectionGate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await DisconnectAsync();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Ignoring error while disconnecting from the PLC on dispose.");
        }
    }

    private async IAsyncEnumerable<DataPoint> ReadUpdatesAsync(
        SharedSessionPool<S7PlusPlcKey, S7PlusPoller>.Lease lease,
        [EnumeratorCancellation] CancellationToken cancellationToken
    )
    {
        PollSubscription subscription = await lease.Session.SubscribeAsync(_source, cancellationToken);
        bool current;

        lock (_subscriptionLock)
        {
            current = ReferenceEquals(Volatile.Read(ref _lease), lease);

            if (current)
            {
                _subscriptions.Add(subscription);
            }
        }

        if (!current)
        {
            // Disconnected while subscribing: leave right away, so the enumeration ends below.
            await subscription.DisposeAsync();
        }

        try
        {
            ChannelReader<VariableUpdate> updates = subscription.Updates;

            while (await WaitToReadAsync(updates, cancellationToken))
            {
                while (updates.TryRead(out VariableUpdate? update))
                {
                    yield return ToDataPoint(update);
                }
            }

            _logger.LogInformation("Stopped reading data source {SourceName} from PLC {Host}.", _source.Name, Host);
        }
        finally
        {
            lock (_subscriptionLock)
            {
                _subscriptions.Remove(subscription);
            }

            await subscription.DisposeAsync();
        }
    }

    /// <summary>Waits for updates; logs and rethrows the failure the poller completed the channel with.</summary>
    private async ValueTask<bool> WaitToReadAsync(ChannelReader<VariableUpdate> updates, CancellationToken ct)
    {
        try
        {
            return await updates.WaitToReadAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Reading data source {SourceName} from PLC {Host} stopped.", _source.Name, Host);
            throw;
        }
    }

    private DataPoint ToDataPoint(VariableUpdate update) =>
        new(
            _source.Id,
            _source.Name,
            update.Variable.Id,
            update.Variable.Name,
            update.Variable.Path,
            update.Value,
            update.PassStarted,
            update.PassFinished,
            update.Quality
        );

    private async Task<IReadOnlyList<DataPoint>> ReadOnceAsync(
        IS7PlusPlc plc,
        S7PlusDataSourceVariable[] variables,
        CancellationToken ct
    )
    {
        S7PlusNode?[] nodes = new S7PlusNode?[variables.Length];

        for (int i = 0; i < variables.Length; i++)
        {
            nodes[i] = await plc.ResolveAsync(variables[i].Path, ct);
        }

        string[] leaves =
        [
            .. nodes.OfType<S7PlusNode>().SelectMany(node => node.LeafPaths()).Distinct(StringComparer.Ordinal),
        ];
        IReadOnlyDictionary<string, LeafValue> values = new Dictionary<string, LeafValue>();
        DateTimeOffset started;

        if (leaves.Length > 0)
        {
            await plc.ResolveTagsAsync(leaves, ct);
            started = _time.GetUtcNow();
            values = await plc.ReadAsync(leaves, ct);
        }
        else
        {
            started = _time.GetUtcNow();
        }

        DateTimeOffset finished = _time.GetUtcNow();

        DataPoint[] dataPoints = new DataPoint[variables.Length];

        for (int i = 0; i < variables.Length; i++)
        {
            (object? value, DataQuality quality) = nodes[i] is { } node
                ? S7PlusStructureValue.Build(node, values)
                : (null, DataQuality.Bad);

            dataPoints[i] = ToDataPoint(new VariableUpdate(variables[i], value, quality, started, finished));
        }

        if (nodes.Any(node => node is null))
        {
            _logger.LogWarning(
                "PLC {Host} has no symbol for {Paths} of data source {SourceName}; they are Bad.",
                Host,
                variables.Where((_, i) => nodes[i] is null).Select(variable => variable.Path),
                _source.Name
            );
        }

        return dataPoints;
    }

    /// <summary>The health of this data source's reads, from the poller's timing of it.</summary>
    private HealthCheckResult ReadHealth(SourceTiming? timing)
    {
        if (timing is null)
        {
            return HealthCheckResult.Healthy("Connected; no tags polled.");
        }

        S7PlusDataSourceConfiguration configuration = _source.Configuration;
        TimeSpan poll = configuration.PollInterval;
        TimeSpan max = configuration.MaxPollInterval;
        TimeSpan? latest = timing.LastRefreshPeriods.Count > 0 ? timing.LastRefreshPeriods[^1] : null;

        Dictionary<string, object> data = new()
        {
            ["pollIntervalMs"] = poll.TotalMilliseconds,
            ["maxPollIntervalMs"] = max.TotalMilliseconds,
            ["lastRefreshPeriodsMs"] = timing.LastRefreshPeriods.Select(period => period.TotalMilliseconds).ToArray(),
            ["lastPassMs"] = timing.LastPassDuration?.TotalMilliseconds ?? 0.0,
            ["tagCount"] = timing.TagCount ?? 0,
        };

        data["sinceLastReadMs"] = timing.SinceLastRead.TotalMilliseconds;

        string description = timing.Status switch
        {
            not HealthStatus.Healthy when timing.SinceLastRead > max => string.Create(
                CultureInfo.InvariantCulture,
                $"No values read for {timing.SinceLastRead.TotalSeconds:0.0} s; the max poll interval is {max.TotalSeconds:0.0} s."
            ),
            HealthStatus.Unhealthy when latest is { } period => string.Create(
                CultureInfo.InvariantCulture,
                $"Values are read every {period.TotalSeconds:0.0} s; the max poll interval is {max.TotalSeconds:0.0} s ({timing.TagCount ?? 0:N0} tags, read takes {timing.LastPassDuration?.TotalMilliseconds ?? 0:0} ms)."
            ),
            HealthStatus.Unhealthy => $"No values read from PLC '{Host}'.",
            HealthStatus.Degraded => DegradedDescription(timing, poll, max),
            _ when latest is { } period => string.Create(
                CultureInfo.InvariantCulture,
                $"Values are read every {period.TotalSeconds:0.0} s; the poll interval is {poll.TotalSeconds:0.0} s."
            ),
            _ => "Connected; no values read yet.",
        };

        if (timing.LastReadFailure is { } failure)
        {
            // A failed read counts as a late one; say why.
            description = $"The latest read failed ({failure}). {description}";
            data["lastReadFailure"] = failure;
        }

        if (timing.BadLeaves.Count > 0)
        {
            data["badTagCount"] = timing.BadLeaves.Count;
        }

        return new HealthCheckResult(timing.Status, description, data: data);
    }

    private static string DegradedDescription(SourceTiming timing, TimeSpan poll, TimeSpan max)
    {
        List<string> parts = [];

        if (timing.UnknownPaths.Count > 0)
        {
            parts.Add($"The PLC has no symbol for {string.Join(", ", timing.UnknownPaths)}.");
        }

        if (timing.BadLeaves.Count > 0)
        {
            parts.Add(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The PLC reports {timing.BadLeaves.Count:N0} tags as bad: {string.Join(", ", timing.BadLeaves.Take(MAX_NAMED_LEAVES))}{(timing.BadLeaves.Count > MAX_NAMED_LEAVES ? ", ..." : "")}."
                )
            );
        }

        IReadOnlyList<ReadClass> classes = timing.LastReadClasses;
        int late = classes.Count(c => c == ReadClass.Late);
        int near = classes.Count(c => c == ReadClass.Near);

        if (late + near > 0 || parts.Count == 0)
        {
            parts.Add(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Of the last {classes.Count} reads, {near} came near and {late} later than the max poll interval of {max.TotalSeconds:0.0} s."
                )
            );
        }

        return string.Join(" ", parts);
    }
}
