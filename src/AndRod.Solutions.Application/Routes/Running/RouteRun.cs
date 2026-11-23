using System.Threading.Channels;
using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Application.DataTargets;
using AndRod.Solutions.Domain.DataTargets;
using Ardalis.Result;
using Microsoft.Extensions.Logging;

namespace AndRod.Solutions.Application.Routes.Running;

/// <summary>
/// One running <see cref="RouteDefinition"/>: subscribes to the source and publishes every value to each target.
/// </summary>
/// <remarks>
/// Each target has a buffer and a loop of its own, so a target that is down or slow neither blocks the source
/// nor the other targets; its buffer drops the oldest values when full. Connections that fail or are lost are
/// retried with a growing delay until the run is stopped.
/// </remarks>
internal sealed class RouteRun
{
    private readonly RouteDefinition _definition;
    private readonly DataSourceConnectorProvider _connectorProvider;
    private readonly DataTargetPublisherProvider _publisherProvider;
    private readonly RouteRunnerOptions _options;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _stopping = new();
    private readonly TargetOutput[] _outputs;
    private Task _running = Task.CompletedTask;

    private RouteRun(
        RouteDefinition definition,
        DataSourceConnectorProvider connectorProvider,
        DataTargetPublisherProvider publisherProvider,
        RouteRunnerOptions options,
        ILogger logger
    )
    {
        _definition = definition;
        Revision = definition.Revision;
        _connectorProvider = connectorProvider;
        _publisherProvider = publisherProvider;
        _options = options;
        _logger = logger;
        _outputs = [.. definition.Targets.Select(t => new TargetOutput(t, options.BufferCapacity))];
    }

    public RouteDefinition Definition => _definition;

    /// <summary>The <see cref="RouteDefinition.Revision"/> this run was started with.</summary>
    public string Revision { get; }

    private string RouteName => _definition.Route.Name;

    public static RouteRun Start(
        RouteDefinition definition,
        DataSourceConnectorProvider connectorProvider,
        DataTargetPublisherProvider publisherProvider,
        RouteRunnerOptions options,
        ILogger logger
    )
    {
        RouteRun run = new(definition, connectorProvider, publisherProvider, options, logger);
        run._running = Task.WhenAll(
            [
                Task.Run(() => run.ReadSourceAsync(run._stopping.Token)),
                .. run._outputs.Select(o => Task.Run(() => run.PublishAsync(o, run._stopping.Token))),
            ]
        );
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
            _logger.LogError(ex, "Route {RouteName} failed while stopping.", RouteName);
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
                Result<IDataSourceConnector> created = _connectorProvider.Create(_definition.Source);

                if (!created.IsSuccess)
                {
                    // Not transient: retried only when the route or source changes.
                    _logger.LogError(
                        "Route {RouteName} cannot read from data source {SourceName}: {Errors}",
                        RouteName,
                        _definition.Source.Name,
                        string.Join(" ", created.Errors)
                    );
                    return;
                }

                await using IDataSourceConnector connector = created.Value;
                Result connected = await connector.ConnectAsync(stopping);

                if (connected.IsSuccess)
                {
                    _logger.LogInformation(
                        "Route {RouteName} is reading from data source {SourceName}.",
                        RouteName,
                        _definition.Source.Name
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
                        "Route {RouteName} lost the connection to data source {SourceName}; reconnecting.",
                        RouteName,
                        _definition.Source.Name
                    );
                }
                else
                {
                    _logger.LogWarning(
                        "Route {RouteName} could not connect to data source {SourceName}: {Errors}",
                        RouteName,
                        _definition.Source.Name,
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
                    "Route {RouteName} failed reading from data source {SourceName}; reconnecting.",
                    RouteName,
                    _definition.Source.Name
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
                    "Route {RouteName} cannot publish to data target {TargetName}: {Errors}",
                    RouteName,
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

                if (!published.IsSuccess)
                {
                    // Not retried: the source keeps sending newer values.
                    output.AddDropped(batch.Count);
                }

                batch.Clear();

                if (published.IsSuccess)
                {
                    if (failing)
                    {
                        failing = false;
                        _logger.LogInformation(
                            "Route {RouteName} is publishing to data target {TargetName} again; up to {Dropped} values were dropped meanwhile.",
                            RouteName,
                            target.Name,
                            output.TakeDroppedCount()
                        );
                    }
                }
                else if (!failing)
                {
                    // Logged once per outage, not per batch.
                    failing = true;
                    _logger.LogWarning(
                        "Route {RouteName} could not publish to data target {TargetName}: {Errors}",
                        RouteName,
                        target.Name,
                        string.Join(" ", published.Errors)
                    );
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            // Stopped.
        }
        catch (Exception ex)
        {
            // Publishers report failures as results; an exception is a bug, so this target stops until the route changes.
            _logger.LogError(ex, "Route {RouteName} stopped publishing to data target {TargetName}.", RouteName, target.Name);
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
                    "Route {RouteName} is publishing to data target {TargetName}.",
                    RouteName,
                    target.Name
                );
                return true;
            }

            _logger.LogWarning(
                "Route {RouteName} could not connect to data target {TargetName}: {Errors}",
                RouteName,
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
