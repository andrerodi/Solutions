using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Base.Connections;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Infrastructure.OpcUa.Sessions;
using Ardalis.Result;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Opc.Ua;
using Opc.Ua.Client;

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
/// <para>
/// While the session reconnects after a lost connection, a running subscription yields a
/// <see cref="DataQuality.Bad"/> data point per variable, and the current values again once reconnected.
/// </para>
/// </remarks>
internal sealed class OpcUaDataSourceConnector : IDataSourceConnector
{
    /// <summary>
    /// First wait before retrying while the server cannot be reached, e.g. to open a new session for a running
    /// subscription; doubles up to <see cref="MaxRetryDelay"/>, see <see cref="NextRetryDelay"/>.
    /// </summary>
    internal static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);
    internal static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(30);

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
    private OpcUaSubscription? _subscription;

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
        OpcUaSession? opcUaSession = await GetCurrentSessionAsync(cancellationToken);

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

        NodeId[] nodeIds = [.. variables.Select(variable => OpcUaDataPointMapper.ParseNodeId(session, variable.Path))];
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
                    browseFailures[i] = DataValue.FromStatusCode(OpcUaDataPointMapper.StatusCodeOf(ex));
                }
            }

            await ReadObjectMembersAsync(session, objects, cancellationToken);

            DateTimeOffset receivedAt = _timeProvider.GetUtcNow();
            DataPoint[] dataPoints = new DataPoint[variables.Length];

            for (int i = 0; i < variables.Length; i++)
            {
                dataPoints[i] = objects[i]?.ToDataPoint(_source, receivedAt, session.MessageContext)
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
        OpcUaSession? opcUaSession = await GetCurrentSessionAsync(cancellationToken);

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
    /// Subscribes to the variables of the data source, yielding a stream of values as <see cref="DataPoint"/>s.
    /// </summary>
    /// <remarks>
    /// Creates one subscription with a monitored item per variable. The subscription is deleted when the
    /// enumeration ends or on <see cref="DisconnectAsync"/>. Only one subscription per connector can be active.
    /// If the session becomes outdated, the subscription is recreated on a new session and the enumeration
    /// continues; it waits, retrying, while the server cannot be reached. If the connection is lost, it yields a
    /// <see cref="DataQuality.Bad"/> data point per variable, and the current values once reconnected.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Not connected, or already subscribed.</exception>
    public IAsyncEnumerable<DataPoint> SubscribeAsync(CancellationToken cancellationToken = default)
    {
        OpcUaSession session = Volatile.Read(ref _lease)?.Session
            ?? throw new InvalidOperationException("Not connected to the OPC UA server.");

        OpcUaSubscription subscription;

        lock (_subscriptionLock)
        {
            if (_subscription is not null)
            {
                throw new InvalidOperationException($"Data source '{_source.Name}' is already subscribed.");
            }

            subscription = StartSubscription(session);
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
            OpcUaSubscription? subscription;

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

    /// <summary>The wait after <paramref name="delay"/>: twice as long, up to <see cref="MaxRetryDelay"/>.</summary>
    internal static TimeSpan NextRetryDelay(TimeSpan delay) =>
        TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaxRetryDelay.Ticks));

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
        OpcUaSubscription subscription,
        [EnumeratorCancellation] CancellationToken cancellationToken
    )
    {
        OpcUaSubscription? current = subscription;
        OpcUaSubscription last = subscription;

        try
        {
            while (current is not null)
            {
                await foreach (DataPoint dataPoint in current.Reader.ReadAllAsync(cancellationToken))
                {
                    yield return dataPoint;
                }

                // The channel ends when the subscription is stopped (disconnect), its session became outdated or it
                // needs the current values after a reconnect.
                current = current.EndedForResubscribe ? await ResubscribeAsync(current, cancellationToken) : null;
                last = current ?? last;
            }
        }
        finally
        {
            await StopSubscriptionAsync(last);
        }
    }

    /// <summary>
    /// Replaces <paramref name="previous"/> with a new subscription: on a new session if its session became
    /// outdated, otherwise on the same session.
    /// </summary>
    /// <returns>The new subscription, or <c>null</c> if the connector was disconnected meanwhile.</returns>
    private async Task<OpcUaSubscription?> ResubscribeAsync(
        OpcUaSubscription previous,
        CancellationToken cancellationToken
    )
    {
        bool outdated = previous.Session.IsOutdated;

        // An outdated session is closed once all its data sources moved on, which deletes its subscriptions; on a
        // session that is kept, the subscription must be deleted, or the server keeps sending its values.
        await previous.StopAsync(deleteOnServer: !outdated);

        OpcUaSession? session = outdated
            ? await RenewSessionAsync(previous.Session, retry: true, cancellationToken)
            : Volatile.Read(ref _lease)?.Session;

        if (session is null)
        {
            return null;
        }

        lock (_subscriptionLock)
        {
            // Disconnect cleared it meanwhile.
            if (!ReferenceEquals(_subscription, previous))
            {
                return null;
            }

            OpcUaSubscription next = StartSubscription(session);
            _subscription = next;

            _logger.LogInformation(
                "Resubscribed data source {SourceName} on {Session} session to OPC UA server {EndpointUrl}.",
                _source.Name,
                outdated ? "a new" : "the same",
                _source.Configuration.EndpointUrl
            );

            return next;
        }
    }

    /// <summary>The session to use, moved to a new one first if it is outdated; <c>null</c> if not connected.</summary>
    private async Task<OpcUaSession?> GetCurrentSessionAsync(CancellationToken cancellationToken)
    {
        OpcUaSession? session = Volatile.Read(ref _lease)?.Session;

        return session is { IsOutdated: true }
            ? await RenewSessionAsync(session, retry: false, cancellationToken)
            : session;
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
        TimeSpan delay = RetryDelay;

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
                delay = NextRetryDelay(delay);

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

    private OpcUaSubscription StartSubscription(OpcUaSession session) =>
        OpcUaSubscription.Start(session, _source, _metrics, _timeProvider, _logger);

    private async ValueTask StopSubscriptionAsync(OpcUaSubscription subscription)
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
}
