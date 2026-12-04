using System.Threading.Channels;
using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Application.DataTargets;
using AndRod.Solutions.Domain.DataTargets;
using Ardalis.Result;
using Microsoft.Extensions.Logging;

namespace AndRod.Solutions.Application.Routes.Running;

/// <summary>
/// One running <see cref="SourceDefinition"/>: subscribes to the source and publishes every value to each target of its routes.
/// </summary>
/// <remarks>
/// Each target has a buffer and a loop of its own, so a target that is down or slow neither blocks the source
/// nor the other targets; its buffer drops the oldest values when full. Connections that fail or are lost are
/// retried with a growing delay until the run is stopped.
/// </remarks>
internal sealed class SourceRun
{
    private readonly DataSourceConnectorProvider _connectorProvider;
    private readonly DataTargetPublisherProvider _publisherProvider;
    private readonly RouteRunnerOptions _options;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _stopping = new();
    private readonly TargetOutput[] _outputs;
    private Task _running = Task.CompletedTask;

    private SourceRun(
        SourceDefinition definition,
        DataSourceConnectorProvider connectorProvider,
        DataTargetPublisherProvider publisherProvider,
        RouteRunnerOptions options,
        ILogger logger
    )
    {
        Definition = definition;
        Revision = definition.Revision;
        _connectorProvider = connectorProvider;
        _publisherProvider = publisherProvider;
        _options = options;
        _logger = logger;
        _outputs = [.. definition.Targets.Select(t => new TargetOutput(t, options.BufferCapacity))];
    }

    public SourceDefinition Definition { get; }

    /// <summary>The <see cref="SourceDefinition.Revision"/> this run was started with.</summary>
    public string Revision { get; }

    private string SourceName => Definition.Source.Name;

    private string RouteNames => string.Join(", ", Definition.RouteNames);

    public static SourceRun Start(
        SourceDefinition definition,
        DataSourceConnectorProvider connectorProvider,
        DataTargetPublisherProvider publisherProvider,
        RouteRunnerOptions options,
        ILogger logger
    )
    {
        SourceRun run = new(definition, connectorProvider, publisherProvider, options, logger);
        run._running = Task.WhenAll([
            Task.Run(() => run.ReadSourceAsync(run._stopping.Token)),
            .. run._outputs.Select(o => Task.Run(() => run.PublishAsync(o, run._stopping.Token))),
        ]);
        return run;
    }

    /// <summary>Stops reading and publishing and closes all connections. Values still buffered are dropped.</summary>
    public async Task StopAsync()
    {
        await _stopping.CancelAsync();

        try
        {
            await _running;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Data source {SourceName} (routes {RouteNames}) failed while stopping.", SourceName, RouteNames);
        }

        _stopping.Dispose();
    }

    /// <summary>Connects to the source and hands every value to all targets, reconnecting when the connection is lost.</summary>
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
                    // Not transient: retried only when the route or source changes.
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
                        foreach (TargetOutput output in _outputs)
                        {
                            // Values below the target's minimum quality are dropped here, unless it publishes them itself.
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
                // Not transient: retried only when the route or target changes. Values for it are dropped.
                output.Buffer.Writer.TryComplete();
                _logger.LogError(
                    "Data source {SourceName} (routes {RouteNames}) cannot publish to data target {TargetName}: {Errors}",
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
                        "Data source {SourceName} (routes {RouteNames}) is publishing to data target {TargetName} again; up to {Dropped} values were dropped meanwhile.",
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
                            "Data source {SourceName} (routes {RouteNames}) could not publish to data target {TargetName}: {Errors}",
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
            // Publishers report failures as results; an exception is a bug, so this target stops until the route changes.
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
                "Data source {SourceName} (routes {RouteNames}) could not connect to data target {TargetName}: {Errors}",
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

    /// <summary>The buffer between the source and one target.</summary>
    private sealed class TargetOutput
    {
        private long _dropped;

        public TargetOutput(DataTarget target, int capacity)
        {
            Target = target;
            Buffer = Channel.CreateBounded<DataPoint>(
                new BoundedChannelOptions(capacity)
                {
                    FullMode = BoundedChannelFullMode.DropOldest,
                    SingleReader = true,
                    SingleWriter = true,
                },
                _ => Interlocked.Increment(ref _dropped)
            );
        }

        public DataTarget Target { get; }

        public Channel<DataPoint> Buffer { get; }

        public void AddDropped(int count) => Interlocked.Add(ref _dropped, count);

        public long TakeDroppedCount() => Interlocked.Exchange(ref _dropped, 0);
    }
}
