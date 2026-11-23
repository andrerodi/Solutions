using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Domain.DataPoints;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Infrastructure.OpcUa.Sessions;
using Ardalis.Result;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Opc.Ua;
using Opc.Ua.Client;
using Opc.Ua.Client.Subscriptions;
using Opc.Ua.Client.Subscriptions.MonitoredItems;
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
/// <para>
/// When the shared session becomes outdated, because the server was restarted or changed its data types or
/// namespaces (see <see cref="OpcUaSession"/>), the connector moves to a new session: a running subscription is
/// recreated there without ending the enumeration, and <see cref="ReadAsync"/> switches before reading.
/// </para>
/// </remarks>
internal sealed class OpcUaDataSourceConnector : IDataSourceConnector
{
    internal static readonly TimeSpan PublishingInterval = TimeSpan.FromMilliseconds(50);
    internal const uint MONITORED_ITEM_QUEUE_SIZE = 10;

    /// <summary>Values buffered for a slow reader; the oldest are dropped beyond this.</summary>
    internal const int SUBSCRIPTION_BUFFER_CAPACITY = 10_000;

    private static readonly TimeSpan DeleteSubscriptionTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How often data change notifications check for monitored items the server rejected. State changes and
    /// keep-alives always check.
    /// </summary>
    internal static readonly TimeSpan MonitoredItemErrorCheckInterval = TimeSpan.FromSeconds(1);

    /// <summary>First wait before retrying to open a new session for a running subscription; doubles up to the max.</summary>
    internal static readonly TimeSpan RenewSessionRetryDelay = TimeSpan.FromSeconds(1);
    internal static readonly TimeSpan MaxRenewSessionRetryDelay = TimeSpan.FromSeconds(30);

    /// <summary>How long <see cref="CheckHealthAsync"/> waits for the server to report its state.</summary>
    internal static readonly TimeSpan HealthCheckReadTimeout = TimeSpan.FromSeconds(5);

    private readonly OpcUaClient _client;
    private readonly OpcUaDataSource _source;
    private readonly OpcUaMetrics _metrics;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<OpcUaDataSourceConnector> _logger;

    /// <summary>The source id as the metrics tag it is, formatted once instead of per data point.</summary>
    private readonly string _sourceIdTag;

    /// <summary>Serializes connect and disconnect.</summary>
    private readonly SemaphoreSlim _connectionGate = new(1, 1);
    private readonly Lock _subscriptionLock = new();

    private SharedSessionPool<OpcUaSessionKey, OpcUaSession>.Lease? _lease;
    private ActiveSubscription? _subscription;

    /// <summary>The members of the objects this connector reads, per session; see <see cref="GetObjectMembersAsync"/>.</summary>
    private readonly ConditionalWeakTable<
        OpcUaSession,
        ConcurrentDictionary<NodeId, IReadOnlyList<OpcUaObjectMember>>
    > _objectMembers = [];

    public OpcUaDataSourceConnector(
        OpcUaClient client,
        OpcUaDataSource source,
        OpcUaMetrics metrics,
        TimeProvider timeProvider,
        ILogger<OpcUaDataSourceConnector> logger
    )
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(metrics);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _client = client;
        _source = source;
        _metrics = metrics;
        _timeProvider = timeProvider;
        _logger = logger;
        _sourceIdTag = source.Id.Value.ToString();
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

            Volatile.Write(ref _lease, await _client.AcquireSessionAsync(_source.Configuration, cancellationToken));

            return Result.Success();
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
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

    public async Task<Result<IReadOnlyList<DataPoint>>> ReadAsync(CancellationToken cancellationToken = default)
    {
        OpcUaSession? opcUaSession = Volatile.Read(ref _lease)?.Session;

        if (opcUaSession is { IsOutdated: true })
        {
            opcUaSession = await RenewSessionAsync(opcUaSession, retry: false, cancellationToken);
        }

        if (opcUaSession is null)
        {
            return Result.Unavailable("Not connected to the OPC UA server.");
        }

        ManagedSession session = opcUaSession.Session;
        OpcUaDataSourceVariable[] variables = [.. _source.OpcUaVariableEndpoints];

        if (variables.Length == 0)
        {
            return Result.Success<IReadOnlyList<DataPoint>>([]);
        }

        NodeId[] nodeIds = [.. variables.Select(variable => ParseNodeId(session, variable.Path))];
        // The value and node class of each: an object has no value, its members are read below.
        ReadValueId[] nodesToRead =
        [
            .. nodeIds.SelectMany(nodeId =>
                new[]
                {
                    new ReadValueId { NodeId = nodeId, AttributeId = Attributes.Value },
                    new ReadValueId { NodeId = nodeId, AttributeId = Attributes.NodeClass },
                }
            ),
        ];

        long started = _timeProvider.GetTimestamp();

        try
        {
            // In chunks: two nodes per variable can exceed the server's MaxNodesPerRead.
            IReadOnlyList<DataValue> results = await session.ReadInChunksAsync(
                nodesToRead,
                TimestampsToReturn.Both,
                cancellationToken
            );

            OpcUaObjectValue?[] objects = new OpcUaObjectValue?[variables.Length];
            // The bad status of objects that could not be browsed, reported as their value.
            DataValue?[] browseFailures = new DataValue?[variables.Length];

            for (int i = 0; i < variables.Length; i++)
            {
                if (OpcUaObjectBrowser.ToNodeClass(results[(2 * i) + 1]) != NodeClass.Object)
                {
                    continue;
                }

                try
                {
                    objects[i] = new OpcUaObjectValue(
                        variables[i],
                        await GetObjectMembersAsync(opcUaSession, nodeIds[i], cancellationToken)
                    );
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    // One object that cannot be browsed must not fail the other variables (as in subscribe).
                    _logger.LogWarning(
                        ex,
                        "Could not browse OPC UA object {Path} of data source {SourceName}.",
                        variables[i].Path,
                        _source.Name
                    );
                    browseFailures[i] = DataValue.FromStatusCode(
                        ex is ServiceResultException sre ? sre.StatusCode : StatusCodes.BadUnexpectedError
                    );
                }
            }

            await ReadObjectMembersAsync(session, objects, cancellationToken);

            DateTimeOffset receivedAt = _timeProvider.GetUtcNow();
            DataPoint[] dataPoints = new DataPoint[variables.Length];

            for (int i = 0; i < variables.Length; i++)
            {
                dataPoints[i] =
                    objects[i]?.ToDataPoint(_source, receivedAt, session.MessageContext)
                    ?? OpcUaDataPointMapper.ToDataPoint(
                        _source,
                        variables[i],
                        browseFailures[i] ?? results[2 * i],
                        receivedAt,
                        session.MessageContext
                    );
                _metrics.RecordReceived(_sourceIdTag, dataPoints[i].Quality, OpcUaMetrics.MODE_READ);
            }

            _metrics.RecordRead(_sourceIdTag, _timeProvider.GetElapsedTime(started), error: null);

            return Result.Success<IReadOnlyList<DataPoint>>(dataPoints);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _metrics.RecordRead(_sourceIdTag, _timeProvider.GetElapsedTime(started), ex);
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

    public async Task<Result<DataSourceBrowseResult>> BrowseAsync(CancellationToken cancellationToken = default)
    {
        OpcUaSession? opcUaSession = Volatile.Read(ref _lease)?.Session;

        if (opcUaSession is { IsOutdated: true })
        {
            opcUaSession = await RenewSessionAsync(opcUaSession, retry: false, cancellationToken);
        }

        if (opcUaSession is null)
        {
            return Result.Unavailable("Not connected to the OPC UA server.");
        }

        try
        {
            return await OpcUaAddressSpaceBrowser.BrowseAsync(opcUaSession.Session, _logger, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(
                ex,
                "Could not browse OPC UA server {EndpointUrl} of data source {SourceName}.",
                _source.Configuration.EndpointUrl,
                _source.Name
            );

            return Result.Unavailable(
                $"Could not browse OPC UA server '{_source.Configuration.EndpointUrl}': {ex.Message}"
            );
        }
    }

    /// <summary>
    /// Subscribes to the variables of the data source, yielding a stream of values as
    /// <see cref="DataPoint"/>s. The subscription is deleted when the enumeration ends or on <see cref="DisconnectAsync"/>.
    /// <remarks>
    /// Creates one subscription with a monitored item per variable. The subscription is deleted when the
    /// enumeration ends or on <see cref="DisconnectAsync"/>. Only one subscription per connector can be active.
    /// If the session becomes outdated, the subscription is recreated on a new session and the enumeration
    /// continues; it waits, retrying, while the server cannot be reached.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Not connected, or already subscribed.</exception>
    /// </summary>
    public IAsyncEnumerable<DataPoint> SubscribeAsync(CancellationToken cancellationToken = default)
    {
        OpcUaSession session =
            Volatile.Read(ref _lease)?.Session
            ?? throw new InvalidOperationException("Not connected to the OPC UA server.");

        ActiveSubscription subscription;

        lock (_subscriptionLock)
        {
            if (_subscription is not null)
            {
                throw new InvalidOperationException($"Data source '{_source.Name}' is already subscribed.");
            }

            subscription = ActiveSubscription.Start(session, _source, _metrics, _timeProvider, _logger);
            _subscription = subscription;
        }

        return ReadSubscriptionAsync(subscription, cancellationToken);
    }

    /// <summary>
    /// Reads the server's own state (<c>Server/ServerStatus/State</c>), which every OPC UA server exposes, over the
    /// shared session. A server that answers but is not <see cref="ServerState.Running"/> is degraded.
    /// </summary>
    public async Task<HealthCheckResult> CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        string endpointUrl = _source.Configuration.EndpointUrl.ToString();
        OpcUaSession? opcUaSession = Volatile.Read(ref _lease)?.Session;

        if (opcUaSession is null)
        {
            return HealthCheckResult.Unhealthy($"Not connected to OPC UA server '{endpointUrl}'.");
        }

        ManagedSession session = opcUaSession.Session;

        // A managed session holds requests back while it reconnects, so asking would only wait.
        if (!session.Connected || session.Reconnecting)
        {
            return HealthCheckResult.Unhealthy($"Lost the connection to OPC UA server '{endpointUrl}'; reconnecting.");
        }

        // Also bounded here: until the keep-alive notices a lost connection, a read is held back as well.
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(HealthCheckReadTimeout);

        try
        {
            IReadOnlyList<DataValue> results = await session.ReadInChunksAsync(
                [new ReadValueId { NodeId = VariableIds.Server_ServerStatus_State, AttributeId = Attributes.Value }],
                TimestampsToReturn.Neither,
                timeout.Token
            );
            DataValue state = results[0];

            // An enumeration is encoded as Int32.
            if (
                StatusCode.IsBad(state.StatusCode)
                || state.WrappedValue.AsBoxedObject(Variant.BoxingBehavior.Legacy) is not int stateValue
            )
            {
                return HealthCheckResult.Degraded(
                    $"OPC UA server '{endpointUrl}' answers but does not report its state: {state.StatusCode}."
                );
            }

            ServerState serverState = (ServerState)stateValue;

            return serverState == ServerState.Running
                ? HealthCheckResult.Healthy($"OPC UA server '{endpointUrl}' is running.")
                : HealthCheckResult.Degraded($"OPC UA server '{endpointUrl}' reports state {serverState}.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy(
                $"OPC UA server '{endpointUrl}' does not answer within {HealthCheckReadTimeout.TotalSeconds:0} seconds."
            );
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy($"OPC UA server '{endpointUrl}' does not answer: {ex.Message}", ex);
        }
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        await _connectionGate.WaitAsync(cancellationToken);

        try
        {
            ActiveSubscription? subscription;

            // Cleared in the same lock it is read in: otherwise ResubscribeAsync could install a new
            // subscription in between, which would keep running on the released session.
            lock (_subscriptionLock)
            {
                subscription = _subscription;
                _subscription = null;
            }

            if (subscription is not null)
            {
                await subscription.StopAsync();
            }

            SharedSessionPool<OpcUaSessionKey, OpcUaSession>.Lease? lease = Interlocked.Exchange(ref _lease, null);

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
            _logger.LogDebug(ex, "Ignoring error while disconnecting from the OPC UA server on dispose.");
        }

        // _connectionGate is deliberately not disposed: a RenewSessionAsync still running (e.g. a read) may
        // use it after this, and an ObjectDisposedException there would skip releasing its new lease.
        // SemaphoreSlim only holds unmanaged resources once AvailableWaitHandle is used, which it is not.
    }

    /// <summary>
    /// Parses with the session's namespace table, so <c>nsu=</c> paths work. An invalid path yields
    /// <see cref="NodeId.Null"/>, for which the server reports a bad status, i.e. a <see cref="DataQuality.Bad"/> value.
    /// </summary>
    private static NodeId ParseNodeId(ManagedSession session, string path)
    {
        return NodeId.TryParse(session.MessageContext, path, out NodeId nodeId) ? nodeId : NodeId.Null;
    }

    /// <summary>
    /// The variables below the object <paramref name="objectId"/>, browsed once per session: reads poll, and a new
    /// session (e.g. after a server restart with a changed model) browses again.
    /// </summary>
    private async Task<IReadOnlyList<OpcUaObjectMember>> GetObjectMembersAsync(
        OpcUaSession session,
        NodeId objectId,
        CancellationToken cancellationToken
    )
    {
        ConcurrentDictionary<NodeId, IReadOnlyList<OpcUaObjectMember>> members = _objectMembers.GetOrCreateValue(
            session
        );

        if (members.TryGetValue(objectId, out IReadOnlyList<OpcUaObjectMember>? cached))
        {
            return cached;
        }

        IReadOnlyList<OpcUaObjectMember> browsed = await OpcUaObjectBrowser.BrowseMembersAsync(
            session.Session,
            objectId,
            _logger,
            cancellationToken
        );

        return members.GetOrAdd(objectId, browsed);
    }

    /// <summary>Reads the current values of the members of all <paramref name="objects"/>.</summary>
    private static async Task ReadObjectMembersAsync(
        ManagedSession session,
        OpcUaObjectValue?[] objects,
        CancellationToken cancellationToken
    )
    {
        (OpcUaObjectValue Object, int Index)[] members =
        [
            .. objects.OfType<OpcUaObjectValue>().SelectMany(o => o.Members.Select((_, index) => (o, index))),
        ];

        if (members.Length == 0)
        {
            return;
        }

        // In chunks: an object can have hundreds of members.
        IReadOnlyList<DataValue> results = await session.ReadInChunksAsync(
            [
                .. members.Select(m => new ReadValueId
                {
                    NodeId = m.Object.Members[m.Index].NodeId,
                    AttributeId = Attributes.Value,
                }),
            ],
            TimestampsToReturn.Both,
            cancellationToken
        );

        for (int i = 0; i < members.Length; i++)
        {
            members[i].Object.SetValue(members[i].Index, results[i]);
        }
    }

    private async IAsyncEnumerable<DataPoint> ReadSubscriptionAsync(
        ActiveSubscription subscription,
        [EnumeratorCancellation] CancellationToken cancellationToken
    )
    {
        ActiveSubscription? current = subscription;
        ActiveSubscription last = subscription;

        try
        {
            while (current is not null)
            {
                await foreach (DataPoint dataPoint in current.Reader.ReadAllAsync(cancellationToken))
                {
                    yield return dataPoint;
                }

                // The channel ends when the subscription is stopped (disconnect) or its session became outdated.
                current = current.EndedBecauseOutdated ? await ResubscribeAsync(current, cancellationToken) : null;
                last = current ?? last;
            }
        }
        finally
        {
            await StopSubscriptionAsync(last);
        }
    }

    /// <summary>
    /// Replaces <paramref name="outdated"/>, whose session became outdated, with a subscription on a new session.
    /// </summary>
    /// <returns>The new subscription, or <c>null</c> if the connector was disconnected meanwhile.</returns>
    private async Task<ActiveSubscription?> ResubscribeAsync(
        ActiveSubscription outdated,
        CancellationToken cancellationToken
    )
    {
        // Not deleted on the server: the outdated session is closed once all its data sources moved on, and
        // closing it deletes its subscriptions.
        await outdated.StopAsync(deleteOnServer: false);

        OpcUaSession? session = await RenewSessionAsync(outdated.Session, retry: true, cancellationToken);

        if (session is null)
        {
            return null;
        }

        lock (_subscriptionLock)
        {
            // Disconnect cleared it meanwhile.
            if (!ReferenceEquals(_subscription, outdated))
            {
                return null;
            }

            ActiveSubscription next = ActiveSubscription.Start(session, _source, _metrics, _timeProvider, _logger);
            _subscription = next;

            _logger.LogInformation(
                "Resubscribed data source {SourceName} on a new session to OPC UA server {EndpointUrl}.",
                _source.Name,
                _source.Configuration.EndpointUrl
            );

            return next;
        }
    }

    /// <summary>
    /// Moves this connector from the <paramref name="outdated"/> session to a new session of the same server.
    /// The outdated session is closed once its last data source moved on.
    /// </summary>
    /// <param name="retry">
    /// Keep trying, with growing delays, while the server cannot be reached. Otherwise give up after one attempt.
    /// </param>
    /// <returns>
    /// The session to use now, or <c>null</c> if the connector is disconnected or, without
    /// <paramref name="retry"/>, the new session could not be opened.
    /// </returns>
    private async Task<OpcUaSession?> RenewSessionAsync(
        OpcUaSession outdated,
        bool retry,
        CancellationToken cancellationToken
    )
    {
        TimeSpan delay = RenewSessionRetryDelay;

        while (true)
        {
            SharedSessionPool<OpcUaSessionKey, OpcUaSession>.Lease? current = Volatile.Read(ref _lease);

            if (current is null)
            {
                return null;
            }

            if (!ReferenceEquals(current.Session, outdated))
            {
                // Already renewed, e.g. by a concurrent read.
                return current.Session;
            }

            SharedSessionPool<OpcUaSessionKey, OpcUaSession>.Lease? acquired = null;

            try
            {
                // The outdated session was retired from the pool, so this opens (or joins) a new session.
                acquired = await _client.AcquireSessionAsync(_source.Configuration, cancellationToken);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(
                    ex,
                    "Could not open a new session for data source {SourceName} to OPC UA server {EndpointUrl}.",
                    _source.Name,
                    _source.Configuration.EndpointUrl
                );
            }

            if (acquired is { Session.IsOutdated: true })
            {
                await acquired.DisposeAsync();
                acquired = null;
            }

            if (acquired is null)
            {
                if (!retry)
                {
                    return null;
                }

                await Task.Delay(delay, _timeProvider, cancellationToken);
                delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaxRenewSessionRetryDelay.Ticks));

                continue;
            }

            SharedSessionPool<OpcUaSessionKey, OpcUaSession>.Lease toRelease = acquired;

            try
            {
                await _connectionGate.WaitAsync(cancellationToken);
            }
            catch
            {
                await acquired.DisposeAsync();
                throw;
            }

            try
            {
                // Only swap if neither a disconnect nor another renew happened meanwhile.
                if (_lease is not null && ReferenceEquals(_lease.Session, outdated))
                {
                    toRelease = _lease;
                    Volatile.Write(ref _lease, acquired);
                }
            }
            finally
            {
                _connectionGate.Release();
            }

            // Either the outdated lease, or the new one if it was not needed.
            await toRelease.DisposeAsync();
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
        private readonly Channel<DataPoint> _channel;
        private readonly OpcUaMetrics _metrics;

        /// <summary>The source id as the metrics tag it is, formatted once instead of per data point.</summary>
        private readonly string _sourceIdTag;

        private readonly TaskCompletionSource _deleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly DataSourceId _sourceId;
        private readonly OpcUaDataSource _source;
        private readonly OpcUaDataSourceVariable[] _variables;

        // Filled before the monitored items are added, and only read afterwards.
        private readonly Dictionary<string, OpcUaDataSourceVariable> _variablesByItemName = [];
        private readonly Dictionary<string, (OpcUaObjectValue Object, int MemberIndex)> _membersByItemName = [];

        private readonly CancellationTokenSource _stopping = new();
        private Task _addMonitoredItems = Task.CompletedTask;
        private readonly TimeProvider _timeProvider;
        private readonly ILogger _logger;
        private readonly SubscriptionOptionsMonitor _options;
        private ISubscription? _subscription;
        private CancellationTokenRegistration _outdatedRegistration;
        private CancellationTokenRegistration _closedRegistration;
        private int _stopped;
        private int _outdated;

        /// <summary>Reports <see cref="CountMonitoredItems"/> while the subscription runs.</summary>
        private IDisposable? _monitoredItemsTracking;

        /// <summary>The last count, reported again if the items cannot be enumerated at the moment.</summary>
        private int _lastMonitoredItemCount;

        /// <summary>Item name to the status code last reported for it; guarded by itself.</summary>
        private readonly Dictionary<string, uint> _reportedItemErrors = [];
        private long _lastItemErrorCheck;

        private ActiveSubscription(
            OpcUaSession session,
            OpcUaDataSource source,
            OpcUaMetrics metrics,
            TimeProvider timeProvider,
            ILogger logger,
            SubscriptionOptionsMonitor options
        )
        {
            Session = session;
            _sourceId = source.Id;
            _source = source;
            _sourceIdTag = source.Id.Value.ToString();
            _metrics = metrics;
            _channel = Channel.CreateBounded<DataPoint>(
                new BoundedChannelOptions(SUBSCRIPTION_BUFFER_CAPACITY)
                {
                    FullMode = BoundedChannelFullMode.DropOldest,
                    SingleReader = true,
                },
                // Otherwise silent: the reader would only see a gap in the values.
                _ => _metrics.RecordDropped(_sourceIdTag)
            );
            _variables = [.. source.OpcUaVariableEndpoints];
            _timeProvider = timeProvider;
            _logger = logger;
            _options = options;
        }

        /// <summary>The session this subscription was created on.</summary>
        public OpcUaSession Session { get; }

        public ChannelReader<DataPoint> Reader => _channel.Reader;

        /// <summary>
        /// Whether the channel ended because the session became outdated, not because the subscription was stopped.
        /// </summary>
        public bool EndedBecauseOutdated => Volatile.Read(ref _outdated) != 0 && Volatile.Read(ref _stopped) == 0;

        public static ActiveSubscription Start(
            OpcUaSession opcUaSession,
            OpcUaDataSource source,
            OpcUaMetrics metrics,
            TimeProvider timeProvider,
            ILogger logger
        )
        {
            ManagedSession session = opcUaSession.Session;

            SubscriptionOptionsMonitor options = new(
                new SubscriptionOptions { PublishingEnabled = true, PublishingInterval = PublishingInterval }
            );
            ActiveSubscription active = new(opcUaSession, source, metrics, timeProvider, logger, options);

            // The subscription is created on the server in the background, also again after a reconnect.
            ISubscription subscription = session.AddSubscription(active, options);
            active._subscription = subscription;
            // In the background: finding the members of objects needs the server.
            active._addMonitoredItems = active.AddMonitoredItemsAsync(session, subscription);
            active._monitoredItemsTracking = metrics.TrackMonitoredItems(
                active._sourceIdTag,
                active.CountMonitoredItems
            );

            // Runs at once if the session is already outdated.
            active._outdatedRegistration = opcUaSession.Outdated.Register(
                static state => ((ActiveSubscription)state!).OnSessionOutdated(),
                active
            );
            // Ends the enumeration if the session is closed under it (e.g. the client is disposed first);
            // without this the reader would wait forever.
            active._closedRegistration = opcUaSession.Closed.Register(
                static state => ((ActiveSubscription)state!)._channel.Writer.TryComplete(),
                active
            );

            return active;
        }

        /// <summary>
        /// Adds a monitored item per variable, and for a variable that names an object one per variable of that
        /// object (see <see cref="OpcUaObjectBrowser"/>), whose values are combined into one data point.
        /// </summary>
        /// <remarks>
        /// Retries, with growing delays, while the node classes cannot be read, e.g. during a reconnect. Never throws.
        /// </remarks>
        private async Task AddMonitoredItemsAsync(ManagedSession session, ISubscription subscription)
        {
            CancellationToken stopping = _stopping.Token;
            NodeId[] nodeIds = [.. _variables.Select(variable => ParseNodeId(session, variable.Path))];
            TimeSpan delay = RenewSessionRetryDelay;
            NodeClass[] nodeClasses;

            while (true)
            {
                try
                {
                    nodeClasses = await OpcUaObjectBrowser.ReadNodeClassesAsync(session, nodeIds, stopping);
                    break;
                }
                catch (OperationCanceledException) when (stopping.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(
                        ex,
                        "Could not read the node classes of data source {SourceId}; retrying in {Delay}.",
                        _sourceId,
                        delay
                    );
                }

                try
                {
                    await Task.Delay(delay, _timeProvider, stopping);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaxRenewSessionRetryDelay.Ticks));
            }

            List<(string ItemName, NodeId NodeId, string Path)> items = [];

            for (int i = 0; i < _variables.Length; i++)
            {
                OpcUaDataSourceVariable variable = _variables[i];
                string itemName = variable.Id.ToString();

                if (nodeClasses[i] != NodeClass.Object)
                {
                    // Also an unknown node: the server rejects its item, which is reported as a bad value.
                    _variablesByItemName[itemName] = variable;
                    items.Add((itemName, nodeIds[i], variable.Path));
                    continue;
                }

                IReadOnlyList<OpcUaObjectMember> members;

                try
                {
                    members = await OpcUaObjectBrowser.BrowseMembersAsync(session, nodeIds[i], _logger, stopping);
                }
                catch (OperationCanceledException) when (stopping.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(
                        ex,
                        "Could not browse OPC UA object {Path} of data source {SourceId}.",
                        variable.Path,
                        _sourceId
                    );
                    WriteBad(
                        variable,
                        ex is ServiceResultException sre ? sre.StatusCode : StatusCodes.BadUnexpectedError
                    );
                    continue;
                }

                if (members.Count == 0)
                {
                    _logger.LogWarning(
                        "OPC UA object {Path} of data source {SourceId} has no variables to monitor.",
                        variable.Path,
                        _sourceId
                    );
                }

                OpcUaObjectValue value = new(variable, members);

                for (int m = 0; m < members.Count; m++)
                {
                    string memberItemName = $"{itemName}/{m}";
                    _membersByItemName[memberItemName] = (value, m);
                    items.Add(
                        (memberItemName, members[m].NodeId, $"{variable.Path}/{string.Join('/', members[m].Path)}")
                    );
                }
            }

            foreach ((string itemName, NodeId nodeId, string path) in items)
            {
                if (stopping.IsCancellationRequested)
                {
                    return;
                }

                MonitoredItemOptions itemOptions = new()
                {
                    StartNodeId = nodeId,
                    AttributeId = Attributes.Value,
                    TimestampsToReturn = TimestampsToReturn.Both,
                    MonitoringMode = MonitoringMode.Reporting,
                    SamplingInterval = PublishingInterval,
                    QueueSize = MONITORED_ITEM_QUEUE_SIZE,
                    DiscardOldest = true,
                };

                if (!subscription.TryAddMonitoredItem(itemName, itemOptions, out _))
                {
                    _metrics.RecordMonitoredItemRejected(_sourceIdTag);
                    _logger.LogWarning("Could not monitor {Path} of data source {SourceId}.", path, _sourceId);
                }
                else
                {
                    _logger.LogDebug("Monitoring {Path} of data source {SourceId}.", path, _sourceId);
                }
            }
        }

        /// <summary>Hands <paramref name="dataPoint"/> to the reader, dropping the oldest buffered one if full.</summary>
        private void Write(DataPoint dataPoint)
        {
            // False only once the channel is completed, i.e. the subscription stopped or moves to a new session.
            if (_channel.Writer.TryWrite(dataPoint))
            {
                _metrics.RecordReceived(_sourceIdTag, dataPoint.Quality, OpcUaMetrics.MODE_SUBSCRIBE);
            }
        }

        private void WriteBad(OpcUaDataSourceVariable variable, StatusCode statusCode)
        {
            Write(
                OpcUaDataPointMapper.ToDataPoint(
                    _source,
                    variable,
                    DataValue.FromStatusCode(statusCode),
                    _timeProvider.GetUtcNow(),
                    Session.Session.MessageContext
                )
            );
        }

        /// <summary>
        /// Deletes the subscription on the server, so the shared session stops sending its values, and ends
        /// the channel. Calling it more than once has no further effect.
        /// </summary>
        /// <param name="deleteOnServer">
        /// <c>false</c> to only remove it from the client, when the session is closed anyway.
        /// </param>
        public async ValueTask StopAsync(bool deleteOnServer = true)
        {
            if (Interlocked.Exchange(ref _stopped, 1) != 0 || _subscription is null)
            {
                return;
            }

            _monitoredItemsTracking?.Dispose();

            // So no monitored item is added to the subscription while it is deleted.
            await _stopping.CancelAsync();
            await _addMonitoredItems;
            await _outdatedRegistration.DisposeAsync();
            await _closedRegistration.DisposeAsync();

            try
            {
                if (deleteOnServer && _subscription.Created)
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
                _stopping.Dispose();
            }
        }

        /// <summary>
        /// The monitored items the server created; not those still being added or that it rejected, which
        /// <see cref="OpcUaMetrics.RecordMonitoredItemRejected"/> counts.
        /// </summary>
        /// <remarks>Called by the metrics exporter, while monitored items may still be added.</remarks>
        private int CountMonitoredItems()
        {
            if (_subscription is not { } subscription)
            {
                return 0;
            }

            try
            {
                int count = 0;

                foreach (IMonitoredItem item in subscription.MonitoredItems.Items)
                {
                    if (item.Created)
                    {
                        count++;
                    }
                }

                Volatile.Write(ref _lastMonitoredItemCount, count);

                return count;
            }
            catch (InvalidOperationException)
            {
                // The collection changed while it was enumerated.
                return Volatile.Read(ref _lastMonitoredItemCount);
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
            // Objects with a changed member; each yields one data point per notification, not one per member.
            List<OpcUaObjectValue>? changedObjects = null;

            foreach (DataValueChange change in notification.Span)
            {
                if (change.MonitoredItem is null)
                {
                    continue;
                }

                if (
                    _membersByItemName.TryGetValue(
                        change.MonitoredItem.Name,
                        out (OpcUaObjectValue Object, int MemberIndex) member
                    )
                )
                {
                    member.Object.SetValue(member.MemberIndex, change.Value);
                    changedObjects ??= [];

                    if (!changedObjects.Contains(member.Object))
                    {
                        changedObjects.Add(member.Object);
                    }

                    continue;
                }

                if (!_variablesByItemName.TryGetValue(change.MonitoredItem.Name, out OpcUaDataSourceVariable? variable))
                {
                    continue;
                }

                Write(
                    OpcUaDataPointMapper.ToDataPoint(
                        _source,
                        variable,
                        change.Value,
                        receivedAt,
                        // Read per notification: the managed session may replace its inner session.
                        Session.Session.MessageContext
                    )
                );
            }

            foreach (OpcUaObjectValue changed in changedObjects ?? [])
            {
                Write(changed.ToDataPoint(_source, receivedAt, Session.Session.MessageContext));
            }

            if (_timeProvider.GetElapsedTime(Volatile.Read(ref _lastItemErrorCheck)) >= MonitoredItemErrorCheckInterval)
            {
                ReportMonitoredItemErrors(subscription);
            }

            return ValueTask.CompletedTask;
        }

        /// <summary>
        /// Writes a <see cref="DataQuality.Bad"/> data point for every variable whose monitored item the server
        /// rejected, e.g. because the node no longer exists after a server restart; without it the variable
        /// would just go silent. Each error is reported once, and again only if it changes.
        /// </summary>
        /// <remarks>
        /// The library keeps the result of creating an item in <see cref="IMonitoredItem.Error"/> and does not
        /// pass it to the handler, so the items are checked on state changes, keep-alives and, throttled, data
        /// changes.
        /// </remarks>
        private void ReportMonitoredItemErrors(ISubscription subscription)
        {
            Volatile.Write(ref _lastItemErrorCheck, _timeProvider.GetTimestamp());
            DateTimeOffset receivedAt = _timeProvider.GetUtcNow();

            lock (_reportedItemErrors)
            {
                foreach (IMonitoredItem item in subscription.MonitoredItems.Items)
                {
                    if (item.Name is null)
                    {
                        continue;
                    }

                    OpcUaDataSourceVariable? variable = null;
                    (OpcUaObjectValue Object, int MemberIndex) member = default;

                    if (
                        !_variablesByItemName.TryGetValue(item.Name, out variable)
                        && !_membersByItemName.TryGetValue(item.Name, out member)
                    )
                    {
                        continue;
                    }

                    if (item.Created || item.Error is not { } error || !ServiceResult.IsBad(error))
                    {
                        // Monitored (again): its values report the quality from now on.
                        _reportedItemErrors.Remove(item.Name);
                        continue;
                    }

                    uint code = error.StatusCode.Code;

                    if (_reportedItemErrors.TryGetValue(item.Name, out uint reported) && reported == code)
                    {
                        continue;
                    }

                    _reportedItemErrors[item.Name] = code;
                    _metrics.RecordMonitoredItemRejected(_sourceIdTag);

                    if (variable is null)
                    {
                        // A member of an object: the object's value reports it, with this member bad.
                        OpcUaObjectValue objectValue = member.Object!;
                        OpcUaObjectMember rejected = objectValue.Members[member.MemberIndex];
                        _logger.LogWarning(
                            "OPC UA server rejected monitoring {Path} ({NodeId}) of data source {SourceId}: {Error}",
                            $"{objectValue.Variable.Path}/{string.Join('/', rejected.Path)}",
                            rejected.NodeId,
                            _sourceId,
                            error
                        );
                        objectValue.SetValue(member.MemberIndex, DataValue.FromStatusCode(error.StatusCode));
                        Write(objectValue.ToDataPoint(_source, receivedAt, Session.Session.MessageContext));

                        continue;
                    }

                    _logger.LogWarning(
                        "OPC UA server rejected monitoring {Path} of data source {SourceId}: {Error}",
                        variable.Path,
                        _sourceId,
                        error
                    );

                    Write(
                        OpcUaDataPointMapper.ToDataPoint(
                            _source,
                            variable,
                            DataValue.FromStatusCode(error.StatusCode),
                            receivedAt,
                            Session.Session.MessageContext
                        )
                    );
                }
            }
        }

        /// <summary>Ends the channel after the buffered values, so the reader moves to a new session.</summary>
        private void OnSessionOutdated()
        {
            Volatile.Write(ref _outdated, 1);
            _channel.Writer.TryComplete();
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
            ReportMonitoredItemErrors(subscription);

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
            else if (state is SubscriptionState.Created or SubscriptionState.Modified)
            {
                // Modified follows creating or recreating the monitored items.
                ReportMonitoredItemErrors(subscription);
            }

            return ValueTask.CompletedTask;
        }
    }
}
