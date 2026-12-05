using System.Threading.Channels;
using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Application.DataTargets;
using AndRod.Solutions.Domain.DataTargets;
using Ardalis.Result;
using Microsoft.Extensions.Logging;

namespace AndRod.Solutions.Application.Routes.Running;

/// <summary>
/// One running <see cref="SourceDefinition"/>: subscribes to the source and publishes every value to each target of
/// its routes.
/// </summary>
/// <remarks>
/// <para>
/// Each target has an output of its own (a buffer, a publish loop and a cancellation), so a target that is down or
/// slow neither blocks the source nor the other targets; its buffer drops the oldest values when full. Connections
/// that fail or are lost are retried with a growing delay until the run is stopped.
/// </para>
/// <para>
/// The targets can change while the source is read (<see cref="UpdateTargetsAsync"/>): the reading loop takes a
/// snapshot of the outputs array for every value, and changes publish a new array instead of changing the old one.
/// </para>
/// </remarks>
internal sealed class SourceRun
{
    private readonly DataSourceConnectorProvider _connectorProvider;
    private readonly DataTargetPublisherProvider _publisherProvider;
    private readonly RouteMetrics _metrics;
    private readonly RouteRunnerOptions _options;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _stopping = new();
    private SourceDefinition _definition;

    /// <summary>The metric tags of the routes of <see cref="_definition"/>; replaced with it.</summary>
    private KeyValuePair<string, object?>[] _routeTags;

    /// <summary>
    /// The current outputs. Never changed in place: replaced as a whole by <see cref="UpdateTargetsAsync"/>, which
    /// is never called concurrently with itself or <see cref="StopAsync"/>.
    /// </summary>
    private TargetOutput[] _outputs;

    private Task _reading = Task.CompletedTask;

    private SourceRun(
        SourceDefinition definition,
        DataSourceConnectorProvider connectorProvider,
        DataTargetPublisherProvider publisherProvider,
        RouteMetrics metrics,
        RouteRunnerOptions options,
        ILogger logger
    )
    {
        _definition = definition;
        _routeTags = RouteTags(definition);
        _metrics = metrics;
        SourceVersion = definition.Source.Version;
        _connectorProvider = connectorProvider;
        _publisherProvider = publisherProvider;
        _options = options;
        _logger = logger;
        _outputs = [.. definition.Targets.Select(NewOutput)];
    }

    /// <summary>
    /// What runs now. Set to a definition of the same source, e.g. with other route names; set its targets with
    /// <see cref="UpdateTargetsAsync"/>.
    /// </summary>
    public SourceDefinition Definition
    {
        get => Volatile.Read(ref _definition);
        set
        {
            Volatile.Write(ref _definition, value);
            Volatile.Write(ref _routeTags, RouteTags(value));
        }
    }

    /// <summary>The <c>Version</c> of the source this run was started with.</summary>
    public long SourceVersion { get; }

    private string SourceName => Definition.Source.Name;

    private string RouteNames => string.Join(", ", Definition.RouteNames);

    public static SourceRun Start(
        SourceDefinition definition,
        DataSourceConnectorProvider connectorProvider,
        DataTargetPublisherProvider publisherProvider,
        RouteMetrics metrics,
        RouteRunnerOptions options,
        ILogger logger
    )
    {
        SourceRun run = new(definition, connectorProvider, publisherProvider, metrics, options, logger);

        foreach (TargetOutput output in run._outputs)
        {
            run.StartPublishing(output);
        }

        run._reading = Task.Run(() => run.ReadSourceAsync(run._stopping.Token));
        return run;
    }

    /// <summary>
    /// Publishes to exactly <paramref name="targets"/> from now on, without interrupting the source: starts an output
    /// for each new target, stops the outputs of removed ones, and restarts the output of a target whose
    /// <c>Version</c> changed. Other outputs keep running with their buffered values.
    /// </summary>
    /// <remarks>Once this returns, no value is handed to a stopped output any more.</remarks>
    public async Task UpdateTargetsAsync(IReadOnlyList<DataTarget> targets)
    {
        TargetOutput[] current = _outputs;
        Dictionary<DataTargetId, TargetOutput> byId = current.ToDictionary(o => o.Target.Id);
        List<TargetOutput> started = [];

        TargetOutput[] next =
        [
            .. targets.Select(target =>
            {
                if (byId.TryGetValue(target.Id, out TargetOutput? output) && output.TargetVersion == target.Version)
                {
                    return output;
                }

                TargetOutput added = NewOutput(target);
                started.Add(added);
                return added;
            }),
        ];

        TargetOutput[] stopped = [.. current.Except(next)];

        if (started.Count == 0 && stopped.Length == 0)
        {
            return;
        }

        // New values go to the new outputs from now on; values still buffered for the old outputs are dropped.
        Volatile.Write(ref _outputs, next);

        foreach (TargetOutput output in stopped)
        {
            // Closed before the publish loop stops: a value the reading loop still hands to it from the previous
            // snapshot is refused.
            output.Buffer.Writer.TryComplete();
        }

        // Stopped before the new ones start, so a restarted target is never connected twice at the same time.
        await Task.WhenAll(stopped.Select(StopPublishingAsync));

        foreach (TargetOutput output in started)
        {
            bool restarted = byId.ContainsKey(output.Target.Id);
            _logger.LogInformation(
                restarted
                    ? "Data source {SourceName} (routes {RouteNames}) reconnects to data target {TargetName} "
                        + "to apply its new configuration."
                    : "Data source {SourceName} (routes {RouteNames}) now publishes to data target {TargetName}.",
                SourceName,
                RouteNames,
                output.Target.Name
            );
            StartPublishing(output);
        }

        foreach (TargetOutput output in stopped.Where(o => !next.Any(n => n.Target.Id == o.Target.Id)))
        {
            _logger.LogInformation(
                "Data source {SourceName} (routes {RouteNames}) no longer publishes to data target {TargetName}.",
                SourceName,
                RouteNames,
                output.Target.Name
            );
        }
    }

    /// <summary>Stops reading and publishing and closes all connections. Values still buffered are dropped.</summary>
    public async Task StopAsync()
    {
        await _stopping.CancelAsync();

        try
        {
            await _reading;
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Data source {SourceName} (routes {RouteNames}) failed while stopping.",
                SourceName,
                RouteNames
            );
        }

        await Task.WhenAll(_outputs.Select(StopPublishingAsync));
        _stopping.Dispose();
    }

    private static KeyValuePair<string, object?>[] RouteTags(SourceDefinition definition) =>
        [.. definition.RouteIds.Select(RouteMetrics.RouteTag)];

    private TargetOutput NewOutput(DataTarget target) => new(target, _options.BufferCapacity, _stopping.Token);

    private void StartPublishing(TargetOutput output) =>
        output.Publishing = Task.Run(() => PublishAsync(output, output.Stopping.Token));

    /// <summary>Stops the publish loop of <paramref name="output"/> and waits until its publisher is closed.</summary>
    private async Task StopPublishingAsync(TargetOutput output)
    {
        await output.Stopping.CancelAsync();

        try
        {
            await output.Publishing;
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Data source {SourceName} (routes {RouteNames}) failed while stopping to publish to data target "
                    + "{TargetName}.",
                SourceName,
                RouteNames,
                output.Target.Name
            );
        }

        output.Stopping.Dispose();
    }

    /// <summary>
    /// Connects to the source and hands every value to the current outputs, reconnecting when the connection is lost.
    /// </summary>
    private async Task ReadSourceAsync(CancellationToken stopping)
    {
        TimeSpan delay = _options.RetryDelay;

        while (!stopping.IsCancellationRequested)
        {
            try
            {
                Result<IDataSourceConnector> created = _connectorProvider.Create(Definition.Source);

                if (!created.IsSuccess)
                {
                    // Not transient: retried only when the source's settings change.
                    _logger.LogError(
                        "Data source {SourceName} (routes {RouteNames}) cannot be read: {Errors}",
                        SourceName,
                        RouteNames,
                        string.Join(" ", created.Errors)
                    );
                    return;
                }

                await using IDataSourceConnector connector = created.Value;
                Result connected = await connector.ConnectAsync(stopping);

                if (connected.IsSuccess)
                {
                    _logger.LogInformation(
                        "Data source {SourceName} (routes {RouteNames}) is being read.",
                        SourceName,
                        RouteNames
                    );

                    await foreach (DataPoint point in connector.SubscribeAsync(stopping))
                    {
                        foreach (KeyValuePair<string, object?> routeTag in Volatile.Read(ref _routeTags))
                        {
                            _metrics.RecordForwarded(routeTag);
                        }

                        foreach (TargetOutput output in Volatile.Read(ref _outputs))
                        {
                            // Values below the target's minimum quality are dropped here, unless it publishes them
                            // itself. A closed buffer (a stopped output) refuses the value.
                            if (output.Target.Configuration.Forwards(point.Quality))
                            {
                                output.Buffer.Writer.TryWrite(point);
                            }
                        }

                        delay = _options.RetryDelay;
                    }

                    _logger.LogWarning(
                        "Data source {SourceName} (routes {RouteNames}) lost the connection; reconnecting.",
                        SourceName,
                        RouteNames
                    );
                }
                else
                {
                    _logger.LogWarning(
                        "Data source {SourceName} (routes {RouteNames}) could not connect: {Errors}",
                        SourceName,
                        RouteNames,
                        string.Join(" ", connected.Errors)
                    );
                }
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Data source {SourceName} (routes {RouteNames}) failed while reading; reconnecting.",
                    SourceName,
                    RouteNames
                );
            }

            if (!await DelayAsync(delay, stopping))
            {
                return;
            }

            delay = NextDelay(delay);
        }
    }

    /// <summary>Connects to the target and publishes its buffered values in batches, reconnecting when needed.</summary>
    private async Task PublishAsync(TargetOutput output, CancellationToken stopping)
    {
        DataTarget target = output.Target;

        try
        {
            Result<IDataTargetPublisher> created = _publisherProvider.Create(target);

            if (!created.IsSuccess)
            {
                // Not transient: retried only when the target's settings change. Values for it are dropped.
                output.Buffer.Writer.TryComplete();
                _logger.LogError(
                    "Data source {SourceName} (routes {RouteNames}) cannot publish to data target {TargetName}: "
                        + "{Errors}",
                    SourceName,
                    RouteNames,
                    target.Name,
                    string.Join(" ", created.Errors)
                );
                return;
            }

            await using IDataTargetPublisher publisher = created.Value;
            List<DataPoint> batch = new(_options.MaxBatchSize);
            bool failing = false;

            while (true)
            {
                if (!publisher.IsConnected && !await ConnectAsync(publisher, target, stopping))
                {
                    return;
                }

                if (!await output.Buffer.Reader.WaitToReadAsync(stopping))
                {
                    return;
                }

                while (batch.Count < _options.MaxBatchSize && output.Buffer.Reader.TryRead(out DataPoint? point))
                {
                    batch.Add(point);
                }

                Result published = await publisher.PublishAsync(batch, stopping);

                if (published.IsSuccess && failing)
                {
                    failing = false;
                    _logger.LogInformation(
                        "Data source {SourceName} (routes {RouteNames}) is publishing to data target {TargetName} "
                            + "again; up to {Dropped} values were dropped meanwhile.",
                        SourceName,
                        RouteNames,
                        target.Name,
                        output.TakeDroppedCount()
                    );
                }
                else if (!published.IsSuccess)
                {
                    // Not retried: the source keeps sending newer values.
                    output.AddDropped(batch.Count);

                    if (!failing)
                    {
                        // Logged once per outage, not per batch.
                        failing = true;
                        _logger.LogWarning(
                            "Data source {SourceName} (routes {RouteNames}) could not publish to data target "
                                + "{TargetName}: {Errors}",
                            SourceName,
                            RouteNames,
                            target.Name,
                            string.Join(" ", published.Errors)
                        );
                    }
                }

                batch.Clear();
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            // Stopped.
        }
        catch (Exception ex)
        {
            // Publishers report failures as results; an exception is a bug, so this target stops until its settings
            // change.
            _logger.LogError(
                ex,
                "Data source {SourceName} (routes {RouteNames}) stopped publishing to data target {TargetName}.",
                SourceName,
                RouteNames,
                target.Name
            );
            output.Buffer.Writer.TryComplete();
        }
    }

    /// <summary>Connects <paramref name="publisher"/>, retrying with a growing delay.</summary>
    /// <returns><c>false</c> if the run was stopped first.</returns>
    private async Task<bool> ConnectAsync(IDataTargetPublisher publisher, DataTarget target, CancellationToken stopping)
    {
        TimeSpan delay = _options.RetryDelay;

        while (true)
        {
            Result connected = await publisher.ConnectAsync(stopping);

            if (connected.IsSuccess)
            {
                _logger.LogInformation(
                    "Data source {SourceName} (routes {RouteNames}) is publishing to data target {TargetName}.",
                    SourceName,
                    RouteNames,
                    target.Name
                );
                return true;
            }

            _logger.LogWarning(
                "Data source {SourceName} (routes {RouteNames}) could not connect to data target {TargetName}: "
                    + "{Errors}",
                SourceName,
                RouteNames,
                target.Name,
                string.Join(" ", connected.Errors)
            );

            if (!await DelayAsync(delay, stopping))
            {
                return false;
            }

            delay = NextDelay(delay);
        }
    }

    private TimeSpan NextDelay(TimeSpan delay) =>
        TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, _options.MaxRetryDelay.Ticks));

    private static async Task<bool> DelayAsync(TimeSpan delay, CancellationToken stopping)
    {
        try
        {
            await Task.Delay(delay, stopping);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>The buffer, publish loop and cancellation between the source and one target.</summary>
    private sealed class TargetOutput
    {
        private long _dropped;

        public TargetOutput(DataTarget target, int capacity, CancellationToken runStopping)
        {
            Target = target;
            TargetVersion = target.Version;
            Stopping = CancellationTokenSource.CreateLinkedTokenSource(runStopping);
            Buffer = Channel.CreateBounded<DataPoint>(
                new BoundedChannelOptions(capacity)
                {
                    FullMode = BoundedChannelFullMode.DropOldest,
                    SingleReader = true,
                    // The reading loop writes; UpdateTargetsAsync completes it when the output stops.
                    SingleWriter = false,
                },
                _ => Interlocked.Increment(ref _dropped)
            );
        }

        public DataTarget Target { get; }

        /// <summary>The <c>Version</c> of the target this output was started with.</summary>
        public long TargetVersion { get; }

        /// <summary>Stops this output only; also cancelled when the whole run stops.</summary>
        public CancellationTokenSource Stopping { get; }

        /// <summary>The publish loop; completed until it is started.</summary>
        public Task Publishing { get; set; } = Task.CompletedTask;

        public Channel<DataPoint> Buffer { get; }

        public void AddDropped(int count) => Interlocked.Add(ref _dropped, count);

        public long TakeDroppedCount() => Interlocked.Exchange(ref _dropped, 0);
    }
}
