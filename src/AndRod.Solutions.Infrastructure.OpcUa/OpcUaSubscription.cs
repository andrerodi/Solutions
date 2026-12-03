using System.Threading.Channels;
using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Domain.DataPoints;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Infrastructure.OpcUa.Sessions;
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
/// The subscription of an <see cref="OpcUaDataSourceConnector"/> on the (possibly shared) session, and the channel
/// its values are written to.
/// </summary>
internal sealed class OpcUaSubscription : ISubscriptionNotificationHandler
{
    internal static readonly TimeSpan PublishingInterval = TimeSpan.FromMilliseconds(50);
    private const uint MONITORED_ITEM_QUEUE_SIZE = 10;

    /// <summary>Values buffered for a slow reader; the oldest are dropped beyond this.</summary>
    private const int BUFFER_CAPACITY = 10_000;

    private static readonly TimeSpan DeleteTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long after reconnecting the variables may take to report a value before the subscription is recreated
    /// to get their current values; see <see cref="OnConnectionRestored"/>.
    /// </summary>
    internal static readonly TimeSpan ReconnectRefreshDelay = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How often data change notifications check for monitored items the server rejected. State changes and
    /// keep-alives always check.
    /// </summary>
    private static readonly TimeSpan MonitoredItemErrorCheckInterval = TimeSpan.FromSeconds(1);

    private readonly Channel<DataPoint> _channel;
    private readonly OpcUaMetrics _metrics;

    /// <summary>The source id as the metrics tag it is, formatted once instead of per data point.</summary>
    private readonly string _sourceIdTag;

    private readonly TaskCompletionSource _deleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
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
    private int _refresh;

    /// <summary>
    /// The variables that were reported bad because the connection was lost and have not reported a value since;
    /// guarded by itself.
    /// </summary>
    private readonly HashSet<DataSourceVariable> _awaitingValue = [];

    /// <summary>Reports <see cref="CountMonitoredItems"/> while the subscription runs.</summary>
    private IDisposable? _monitoredItemsTracking;

    /// <summary>The last count, reported again if the items cannot be enumerated at the moment.</summary>
    private int _lastMonitoredItemCount;

    /// <summary>Item name to the status code last reported for it; guarded by itself.</summary>
    private readonly Dictionary<string, uint> _reportedItemErrors = [];
    private long _lastItemErrorCheck;

    private OpcUaSubscription(
        OpcUaSession session,
        OpcUaDataSource source,
        OpcUaMetrics metrics,
        TimeProvider timeProvider,
        ILogger logger,
        SubscriptionOptionsMonitor options
    )
    {
        Session = session;
        _source = source;
        _sourceIdTag = source.Id.Value.ToString();
        _metrics = metrics;
        _channel = Channel.CreateBounded<DataPoint>(
            new BoundedChannelOptions(BUFFER_CAPACITY)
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
    /// Whether the channel ended for the subscription to be recreated, not because it was stopped: on a new session
    /// if its session became outdated, otherwise on the same session to get the current values after a reconnect.
    /// </summary>
    public bool EndedForResubscribe =>
        (Volatile.Read(ref _outdated) != 0 || Volatile.Read(ref _refresh) != 0) && Volatile.Read(ref _stopped) == 0;

    public static OpcUaSubscription Start(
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
        OpcUaSubscription active = new(opcUaSession, source, metrics, timeProvider, logger, options);

        // The subscription is created on the server in the background, also again after a reconnect.
        ISubscription subscription = session.AddSubscription(active, options);
        active._subscription = subscription;
        // In the background: finding the members of objects needs the server.
        active._addMonitoredItems = active.AddMonitoredItemsAsync(session, subscription);
        active._monitoredItemsTracking = metrics.TrackMonitoredItems(active._sourceIdTag, active.CountMonitoredItems);

        // Runs at once if the session is already outdated.
        active._outdatedRegistration = opcUaSession.Outdated.Register(
            static state => ((OpcUaSubscription)state!).OnSessionOutdated(),
            active
        );
        // Ends the enumeration if the session is closed under it (e.g. the client is disposed first);
        // without this the reader would wait forever.
        active._closedRegistration = opcUaSession.Closed.Register(
            static state => ((OpcUaSubscription)state!)._channel.Writer.TryComplete(),
            active
        );
        opcUaSession.ConnectionLost += active.OnConnectionLost;
        opcUaSession.ConnectionRestored += active.OnConnectionRestored;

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
        NodeId[] nodeIds = [.. _variables.Select(variable => OpcUaDataPointMapper.ParseNodeId(session, variable.Path))];
        TimeSpan delay = OpcUaDataSourceConnector.RetryDelay;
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
                    _source.Id,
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

            delay = OpcUaDataSourceConnector.NextRetryDelay(delay);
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
                    _source.Id
                );
                Write(
                    variable,
                    DataValue.FromStatusCode(OpcUaDataPointMapper.StatusCodeOf(ex)),
                    _timeProvider.GetUtcNow()
                );
                continue;
            }

            if (members.Count == 0)
            {
                _logger.LogWarning(
                    "OPC UA object {Path} of data source {SourceId} has no variables to monitor.",
                    variable.Path,
                    _source.Id
                );
            }

            OpcUaObjectValue value = new(variable, members);

            for (int m = 0; m < members.Count; m++)
            {
                string memberItemName = $"{itemName}/{m}";
                _membersByItemName[memberItemName] = (value, m);
                items.Add((memberItemName, members[m].NodeId, $"{variable.Path}/{string.Join('/', members[m].Path)}"));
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
                _logger.LogWarning("Could not monitor {Path} of data source {SourceId}.", path, _source.Id);
            }
            else
            {
                _logger.LogDebug("Monitoring {Path} of data source {SourceId}.", path, _source.Id);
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

    // The message context is read per value: the managed session may replace its inner session.
    private void Write(OpcUaDataSourceVariable variable, DataValue value, DateTimeOffset receivedAt) =>
        Write(OpcUaDataPointMapper.ToDataPoint(_source, variable, value, receivedAt, Session.Session.MessageContext));

    private void Write(OpcUaObjectValue objectValue, DateTimeOffset receivedAt) =>
        Write(objectValue.ToDataPoint(_source, receivedAt, Session.Session.MessageContext));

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
        Session.ConnectionLost -= OnConnectionLost;
        Session.ConnectionRestored -= OnConnectionRestored;

        try
        {
            if (deleteOnServer && _subscription.Created)
            {
                // Disabling deletes the subscription on the server; disposing alone would only remove
                // it from the client and leave it running on the session other data sources still use.
                _options.Update(_options.CurrentValue with { Disabled = true });
                await _deleted.Task.WaitAsync(DeleteTimeout);
            }
        }
        catch (TimeoutException)
        {
            _logger.LogWarning(
                "OPC UA server did not confirm deleting the subscription of data source {SourceId}.",
                _source.Id
            );
        }
        finally
        {
            // Completed first: the reader must not wait forever if disposing fails.
            _channel.Writer.TryComplete();
            await _subscription.DisposeAsync();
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
                ReceivedValue(member.Object.Variable);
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

            ReceivedValue(variable);
            Write(variable, change.Value, receivedAt);
        }

        foreach (OpcUaObjectValue changed in changedObjects ?? [])
        {
            Write(changed, receivedAt);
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

                DataValue bad = DataValue.FromStatusCode(error.StatusCode);

                if (variable is not null)
                {
                    _logger.LogWarning(
                        "OPC UA server rejected monitoring {Path} of data source {SourceId}: {Error}",
                        variable.Path,
                        _source.Id,
                        error
                    );
                    Write(variable, bad, receivedAt);
                }
                else
                {
                    // A member of an object: the object's value reports it, with this member bad.
                    OpcUaObjectValue objectValue = member.Object!;
                    OpcUaObjectMember rejected = objectValue.Members[member.MemberIndex];
                    _logger.LogWarning(
                        "OPC UA server rejected monitoring {Path} ({NodeId}) of data source {SourceId}: {Error}",
                        $"{objectValue.Variable.Path}/{string.Join('/', rejected.Path)}",
                        rejected.NodeId,
                        _source.Id,
                        error
                    );
                    objectValue.SetValue(member.MemberIndex, bad);
                    Write(objectValue, receivedAt);
                }
            }
        }
    }

    /// <summary>Ends the channel after the buffered values, so the reader moves to a new session.</summary>
    private void OnSessionOutdated()
    {
        Volatile.Write(ref _outdated, 1);
        _channel.Writer.TryComplete();
    }

    /// <summary>
    /// Writes a <see cref="DataQuality.Bad"/> data point for every variable: until the session reconnects, no
    /// values arrive, and the reader could not tell that from values that do not change.
    /// </summary>
    private void OnConnectionLost(StatusCode status)
    {
        DateTimeOffset receivedAt = _timeProvider.GetUtcNow();
        DataValue bad = DataValue.FromStatusCode(status);

        lock (_awaitingValue)
        {
            _awaitingValue.UnionWith(_variables);
        }

        foreach (OpcUaDataSourceVariable variable in _variables)
        {
            Write(variable, bad, receivedAt);
        }
    }

    private void ReceivedValue(DataSourceVariable variable)
    {
        lock (_awaitingValue)
        {
            _awaitingValue.Remove(variable);
        }
    }

    /// <summary>
    /// Recreates the subscription if a variable has not reported a value <see cref="ReconnectRefreshDelay"/> after
    /// reconnecting, so the new monitored items send the current values, which replace the bad ones written on
    /// <see cref="OnConnectionLost"/>.
    /// </summary>
    /// <remarks>
    /// The library restores the subscription by itself. If the server lost it (e.g. it restarted), the library
    /// creates new monitored items, which send their current values. If the subscription survived on the server,
    /// only the values that changed are sent; the others would stay bad. Recreating it at once would race with the
    /// library's own recovery, hence the delay.
    /// </remarks>
    private void OnConnectionRestored()
    {
        _ = RefreshAfterReconnectAsync();
    }

    private async Task RefreshAfterReconnectAsync()
    {
        try
        {
            await Task.Delay(ReconnectRefreshDelay, _timeProvider, _stopping.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            // Stopped meanwhile.
            return;
        }

        int awaiting;

        lock (_awaitingValue)
        {
            awaiting = _awaitingValue.Count;
        }

        if (awaiting == 0)
        {
            return;
        }

        _logger.LogInformation(
            "{Count} variables of data source {SourceId} reported no value since reconnecting; resubscribing to get "
                + "their current values.",
            awaiting,
            _source.Id
        );
        Volatile.Write(ref _refresh, 1);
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
