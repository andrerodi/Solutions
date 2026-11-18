using System.Runtime.CompilerServices;
using System.Threading.Channels;
using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Infrastructure.OpcUa.Sessions;
using Ardalis.Result;
using Microsoft.Extensions.Logging;
using Opc.Ua;
using Opc.Ua.Client;
using Opc.Ua.Client.Subscriptions;
using MonitoredItemOptions = Opc.Ua.Client.Subscriptions.MonitoredItems.MonitoredItemOptions;
using SubscriptionOptions = Opc.Ua.Client.Subscriptions.SubscriptionOptions;
using SubscriptionState = Opc.Ua.Client.Subscriptions.SubscriptionState;

namespace AndRod.Solutions.Infrastructure.OpcUa;

/// <summary>
/// Reads the variables of an <see cref="OpcUaDataSource"/> from an OPC UA server.
/// </summary>
/// <remarks>
/// The session comes from <see cref="OpcUaClient"/>, so all data sources of the same server share one session;
/// <see cref="DisconnectAsync"/> only closes it if no other data source still uses it. Each connector does
/// own its subscription, which it deletes on disconnect so the shared session does not keep sending its values.
/// </remarks>
internal sealed class OpcUaDataSourceConnector : IDataSourceConnector
{
    internal static readonly TimeSpan PublishingInterval = TimeSpan.FromMilliseconds(50);
    internal const uint MONITORED_ITEM_QUEUE_SIZE = 10;

    /// <summary>Values buffered for a slow reader; the oldest are dropped beyond this.</summary>
    internal const int SUBSCRIPTION_BUFFER_CAPACITY = 10_000;

    private static readonly TimeSpan DeleteSubscriptionTimeout = TimeSpan.FromSeconds(5);

    private readonly OpcUaClient _client;
    private readonly OpcUaDataSource _source;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<OpcUaDataSourceConnector> _logger;

    /// <summary>Serializes connect and disconnect.</summary>
    private readonly SemaphoreSlim _connectionGate = new(1, 1);
    private readonly Lock _subscriptionLock = new();

    private SharedSessionPool<OpcUaSessionKey, ManagedSession>.Lease? _lease;
    private ActiveSubscription? _subscription;

    public OpcUaDataSourceConnector(
        OpcUaClient client,
        OpcUaDataSource source,
        TimeProvider timeProvider,
        ILogger<OpcUaDataSourceConnector> logger
    )
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _client = client;
        _source = source;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public DataSourceId SourceId => _source.Id;

    public bool IsConnected => Volatile.Read(ref _lease) is not null;

    public async Task<Result> ConnectAsync(CancellationToken cancellationToken = default)
    {
        await _connectionGate.WaitAsync(cancellationToken);

        try
        {
            if (_lease is not null)
            {
                return Result.Success();
            }

            Volatile.Write(
                ref _lease,
                await _client.AcquireSessionAsync(_source.Configuration, cancellationToken)
            );

            return Result.Success();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                ex,
                "Could not connect data source {SourceName} to OPC UA server {EndpointUrl}.",
                _source.Name,
                _source.Configuration.EndpointUrl
            );

            return Result.Unavailable(
                $"Could not connect to OPC UA server '{_source.Configuration.EndpointUrl}': {ex.Message}"
            );
        }
        finally
        {
            _connectionGate.Release();
        }
    }

    public async Task<Result<IReadOnlyList<DataPoint>>> ReadAsync(
        CancellationToken cancellationToken = default
    )
    {
        ManagedSession? session = Volatile.Read(ref _lease)?.Session;

        if (session is null)
        {
            return Result.Unavailable("Not connected to the OPC UA server.");
        }

        OpcUaDataSourceVariable[] variables = [.. _source.OpcUaVariableEndpoints];

        if (variables.Length == 0)
        {
            return Result.Success<IReadOnlyList<DataPoint>>([]);
        }

        ReadValueId[] nodesToRead =
        [
            .. variables.Select(variable => new ReadValueId
            {
                NodeId = ParseNodeId(session, variable.Path),
                AttributeId = Attributes.Value,
            }),
        ];

        try
        {
            // maxAge 0: read the current value from the device, not a value cached by the server.
            ReadResponse response = await session.ReadAsync(
                null,
                0,
                TimestampsToReturn.Both,
                nodesToRead,
                cancellationToken
            );

            if (response.Results.Count != variables.Length)
            {
                return Result.Unavailable(
                    $"OPC UA server returned {response.Results.Count} values for {variables.Length} variables."
                );
            }

            DateTimeOffset receivedAt = _timeProvider.GetUtcNow();
            DataPoint[] dataPoints = new DataPoint[variables.Length];

            for (int i = 0; i < variables.Length; i++)
            {
                dataPoints[i] = OpcUaDataPointMapper.ToDataPoint(
                    _source.Id,
                    variables[i],
                    response.Results[i],
                    receivedAt,
                    session.MessageContext
                );
            }

            return Result.Success<IReadOnlyList<DataPoint>>(dataPoints);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                ex,
                "Could not read data source {SourceName} from OPC UA server {EndpointUrl}.",
                _source.Name,
                _source.Configuration.EndpointUrl
            );

            return Result.Unavailable(
                $"Could not read from OPC UA server '{_source.Configuration.EndpointUrl}': {ex.Message}"
            );
        }
    }

    /// <summary>
    /// Subscribes to the variables of the data source, yielding a stream of values as
    /// <see cref="DataPoint"/>s. The subscription is deleted when the enumeration ends or on <see cref="DisconnectAsync"/>.
    /// <remarks>
    /// Creates one subscription with a monitored item per variable. The subscription is deleted when the
    /// enumeration ends or on <see cref="DisconnectAsync"/>. Only one subscription per connector can be active.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Not connected, or already subscribed.</exception>
    /// </summary>
    public IAsyncEnumerable<DataPoint> SubscribeAsync(CancellationToken cancellationToken = default)
    {
        ManagedSession session =
            Volatile.Read(ref _lease)?.Session
            ?? throw new InvalidOperationException("Not connected to the OPC UA server.");

        ActiveSubscription subscription;

        lock (_subscriptionLock)
        {
            if (_subscription is not null)
            {
                throw new InvalidOperationException(
                    $"Data source '{_source.Name}' is already subscribed."
                );
            }

            subscription = ActiveSubscription.Start(session, _source, _timeProvider, _logger);
            _subscription = subscription;
        }

        return ReadSubscriptionAsync(subscription, cancellationToken);
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        await _connectionGate.WaitAsync(cancellationToken);

        try
        {
            ActiveSubscription? subscription;

            lock (_subscriptionLock)
            {
                subscription = _subscription;
            }

            if (subscription is not null)
            {
                await StopSubscriptionAsync(subscription);
            }

            SharedSessionPool<OpcUaSessionKey, ManagedSession>.Lease? lease = Interlocked.Exchange(
                ref _lease,
                null
            );

            if (lease is not null)
            {
                // Closes the session only if this was the last data source using it.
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
            _logger.LogDebug(
                ex,
                "Ignoring error while disconnecting from the OPC UA server on dispose."
            );
        }

        _connectionGate.Dispose();
    }

    /// <summary>
    /// Parses with the session's namespace table, so <c>nsu=</c> paths work. An invalid path yields
    /// <see cref="NodeId.Null"/>, for which the server reports a bad status, i.e. a <see cref="DataQuality.Bad"/> value.
    /// </summary>
    private static NodeId ParseNodeId(ManagedSession session, string path)
    {
        return NodeId.TryParse(session.MessageContext, path, out NodeId nodeId)
            ? nodeId
            : NodeId.Null;
    }

    private async IAsyncEnumerable<DataPoint> ReadSubscriptionAsync(
        ActiveSubscription subscription,
        [EnumeratorCancellation] CancellationToken cancellationToken
    )
    {
        try
        {
            await foreach (
                DataPoint dataPoint in subscription.Reader.ReadAllAsync(cancellationToken)
            )
            {
                yield return dataPoint;
            }
        }
        finally
        {
            await StopSubscriptionAsync(subscription);
        }
    }

    private async ValueTask StopSubscriptionAsync(ActiveSubscription subscription)
    {
        lock (_subscriptionLock)
        {
            if (ReferenceEquals(_subscription, subscription))
            {
                _subscription = null;
            }
        }

        await subscription.StopAsync();
    }

    /// <summary>
    /// One subscription of this connector on the (possibly shared) session, and the channel its values are
    /// written to.
    /// </summary>
    private sealed class ActiveSubscription : ISubscriptionNotificationHandler
    {
        private readonly Channel<DataPoint> _channel = Channel.CreateBounded<DataPoint>(
            new BoundedChannelOptions(SUBSCRIPTION_BUFFER_CAPACITY)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
            }
        );

        private readonly TaskCompletionSource _deleted = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        private readonly DataSourceId _sourceId;
        private readonly Dictionary<string, OpcUaDataSourceVariable> _variablesByItemName;
        private readonly TimeProvider _timeProvider;
        private readonly ILogger _logger;
        private readonly SubscriptionOptionsMonitor _options;
        private readonly IServiceMessageContext _messageContext;
        private ISubscription? _subscription;
        private int _stopped;

        private ActiveSubscription(
            OpcUaDataSource source,
            TimeProvider timeProvider,
            ILogger logger,
            SubscriptionOptionsMonitor options,
            IServiceMessageContext messageContext
        )
        {
            _sourceId = source.Id;
            _variablesByItemName = source.OpcUaVariableEndpoints.ToDictionary(v => v.Id.ToString());
            _timeProvider = timeProvider;
            _logger = logger;
            _options = options;
            _messageContext = messageContext;
        }

        public ChannelReader<DataPoint> Reader => _channel.Reader;

        public static ActiveSubscription Start(
            ManagedSession session,
            OpcUaDataSource source,
            TimeProvider timeProvider,
            ILogger logger
        )
        {
            SubscriptionOptionsMonitor options = new(
                new SubscriptionOptions
                {
                    PublishingEnabled = true,
                    PublishingInterval = PublishingInterval,
                }
            );
            ActiveSubscription active = new(
                source,
                timeProvider,
                logger,
                options,
                session.MessageContext
            );

            // The subscription is created on the server in the background, also again after a reconnect.
            ISubscription subscription = session.AddSubscription(active, options);
            active._subscription = subscription;

            foreach (
                (string itemName, OpcUaDataSourceVariable variable) in active._variablesByItemName
            )
            {
                MonitoredItemOptions itemOptions = new()
                {
                    StartNodeId = ParseNodeId(session, variable.Path),
                    AttributeId = Attributes.Value,
                    TimestampsToReturn = TimestampsToReturn.Both,
                    MonitoringMode = MonitoringMode.Reporting,
                    SamplingInterval = PublishingInterval,
                    QueueSize = MONITORED_ITEM_QUEUE_SIZE,
                    DiscardOldest = true,
                };

                if (!subscription.TryAddMonitoredItem(itemName, itemOptions, out _))
                {
                    logger.LogWarning(
                        "Could not monitor {Path} of data source {SourceId}.",
                        variable.Path,
                        source.Id
                    );
                }
            }

            return active;
        }

        /// <summary>
        /// Deletes the subscription on the server, so the shared session stops sending its values, and ends
        /// the channel. Calling it more than once has no further effect.
        /// </summary>
        public async ValueTask StopAsync()
        {
            if (Interlocked.Exchange(ref _stopped, 1) != 0 || _subscription is null)
            {
                return;
            }

            try
            {
                if (_subscription.Created)
                {
                    // Disabling deletes the subscription on the server; disposing alone would only remove
                    // it from the client and leave it running on the session other data sources still use.
                    _options.Update(_options.CurrentValue with { Disabled = true });
                    await _deleted.Task.WaitAsync(DeleteSubscriptionTimeout);
                }
            }
            catch (TimeoutException)
            {
                _logger.LogWarning(
                    "OPC UA server did not confirm deleting the subscription of data source {SourceId}.",
                    _sourceId
                );
            }
            finally
            {
                await _subscription.DisposeAsync();
                _channel.Writer.TryComplete();
            }
        }

        public ValueTask OnDataChangeNotificationAsync(
            ISubscription subscription,
            uint sequenceNumber,
            DateTime publishTime,
            ReadOnlyMemory<DataValueChange> notification,
            PublishState publishStateMask,
            IReadOnlyList<string> stringTable
        )
        {
            DateTimeOffset receivedAt = _timeProvider.GetUtcNow();

            foreach (DataValueChange change in notification.Span)
            {
                if (
                    change.MonitoredItem is null
                    || !_variablesByItemName.TryGetValue(
                        change.MonitoredItem.Name,
                        out OpcUaDataSourceVariable? variable
                    )
                )
                {
                    continue;
                }

                _channel.Writer.TryWrite(
                    OpcUaDataPointMapper.ToDataPoint(
                        _sourceId,
                        variable,
                        change.Value,
                        receivedAt,
                        _messageContext
                    )
                );
            }

            return ValueTask.CompletedTask;
        }

        public ValueTask OnEventDataNotificationAsync(
            ISubscription subscription,
            uint sequenceNumber,
            DateTime publishTime,
            ReadOnlyMemory<EventNotification> notification,
            PublishState publishStateMask,
            IReadOnlyList<string> stringTable
        )
        {
            // Only data changes are monitored.
            return ValueTask.CompletedTask;
        }

        public ValueTask OnKeepAliveNotificationAsync(
            ISubscription subscription,
            uint sequenceNumber,
            DateTime publishTime,
            PublishState publishStateMask
        )
        {
            return ValueTask.CompletedTask;
        }

        public ValueTask OnSubscriptionStateChangedAsync(
            ISubscription subscription,
            SubscriptionState state,
            PublishState publishStateMask,
            CancellationToken ct
        )
        {
            if (state == SubscriptionState.Deleted)
            {
                _deleted.TrySetResult();
            }

            return ValueTask.CompletedTask;
        }
    }
}
