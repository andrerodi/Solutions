using Microsoft.Extensions.Logging;
using Opc.Ua;
using Opc.Ua.Client;
using Opc.Ua.Client.ModelChange;

namespace AndRod.Solutions.Infrastructure.OpcUa.Sessions;

/// <summary>
/// A shared <see cref="ManagedSession"/> that notices when the server's address space no longer matches what the
/// session loaded at connect: its custom structure types and its namespace table.
/// </summary>
/// <remarks>
/// <para>
/// The session is outdated when the server reports a model change that affects data types or namespaces, or when
/// the server session was replaced (e.g. after a server restart) and the server's namespace table or the definition
/// of a loaded data type differs from the <see cref="ServerModelSnapshot"/> taken at connect. If a restart changed
/// neither, the session is kept and data types added meanwhile are loaded into it.
/// </para>
/// <para>
/// An outdated session is not repaired in place: the complex type system skips every type id it already knows,
/// so a changed structure would keep its old definition. Instead, the session is retired from the pool and every
/// data source moves to a new session, which loads the current types and namespace table.
/// </para>
/// </remarks>
internal sealed class OpcUaSession
{
    /// <summary>How long comparing the server's model after a server session change may take.</summary>
    internal static readonly TimeSpan ModelCheckTimeout = TimeSpan.FromSeconds(30);

    private readonly Action<OpcUaSession> _onOutdated;
    private readonly string _endpointUrl;
    private readonly OpcUaMetrics _metrics;
    private readonly ILogger _logger;
    private readonly IModelChangeTracker? _modelChange;
    private readonly CancellationTokenSource _outdated = new();

    /// <summary>Cancelled by <see cref="Detach"/>, to abort a running model check.</summary>
    private readonly CancellationTokenSource _detached = new();

    /// <summary>Runs one model check at a time.</summary>
    private readonly SemaphoreSlim _modelCheck = new(1, 1);

    /// <summary>Null if it could not be taken: every server session change then makes the session outdated.</summary>
    private ServerModelSnapshot? _snapshot;
    private int _isOutdated;

    /// <param name="onOutdated">
    /// Called once when the session becomes outdated, before <see cref="Outdated"/> is cancelled, so a new
    /// session can be acquired by then.
    /// </param>
    /// <param name="snapshot">The server's model as loaded at connect, or <c>null</c> if it could not be read.</param>
    /// <param name="endpointUrl">The server's endpoint, to tag the metrics of this session with.</param>
    public OpcUaSession(
        ManagedSession session,
        ServerModelSnapshot? snapshot,
        Action<OpcUaSession> onOutdated,
        string endpointUrl,
        OpcUaMetrics metrics,
        ILogger logger
    )
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(onOutdated);
        ArgumentNullException.ThrowIfNull(endpointUrl);
        ArgumentNullException.ThrowIfNull(metrics);
        ArgumentNullException.ThrowIfNull(logger);

        Session = session;
        _snapshot = snapshot;
        _onOutdated = onOutdated;
        _endpointUrl = endpointUrl;
        _metrics = metrics;
        _logger = logger;
        // Captured once: the token stays usable after the session was closed.
        Outdated = _outdated.Token;

        session.SessionGenerationChanged += OnSessionGenerationChanged;
        // Null if model change tracking was not enabled on the session.
        _modelChange = session.ModelChange;

        if (_modelChange is not null)
        {
            _modelChange.ModelChanged += OnModelChanged;
        }
    }

    public ManagedSession Session { get; }

    public bool IsOutdated => Volatile.Read(ref _isOutdated) != 0;

    /// <summary>Cancelled once the session is outdated. Use a new session from then on.</summary>
    public CancellationToken Outdated { get; }

    /// <summary>
    /// Cancelled once the session is detached before closing, e.g. when the client shuts down while data
    /// sources still use it. Unlike <see cref="Outdated"/>, there is no new session to move to.
    /// </summary>
    public CancellationToken Closed => _detached.Token;

    /// <summary>
    /// Whether a model change reported by the server may have changed the definition of a structure type or the
    /// namespace table.
    /// </summary>
    /// <remarks>Errs on the side of <c>true</c>: a false positive only costs one reconnect.</remarks>
    internal static bool IsStructuralChange(ModelChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);

        // The server did not say what changed, or added namespaces (indexes of existing NodeIds may differ).
        if (change.RequiresFullCacheInvalidation || change.NamespaceTableRefreshed)
        {
            return true;
        }

        foreach (ModelChange item in change.Changes)
        {
            // Verb is a bit mask (OPC UA Part 3, ModelChangeStructureDataType).
            ModelChangeVerb verb = item.Verb;

            // The DataType attribute of a variable changed.
            if ((verb & ModelChangeVerb.DataTypeChanged) != 0)
            {
                return true;
            }

            // A data type encoding or (V1.03) type dictionary was added or removed.
            if (
                item.TypeDefinition == ObjectTypeIds.DataTypeEncodingType
                || item.TypeDefinition == VariableTypeIds.DataTypeDictionaryType
                || item.TypeDefinition == VariableTypeIds.DataTypeDescriptionType
            )
            {
                return true;
            }

            // A node without a type definition was added or removed. DataType nodes have none (as do methods and
            // other type nodes, which only cause an unnecessary reconnect).
            if (
                (verb & (ModelChangeVerb.NodeAdded | ModelChangeVerb.NodeDeleted)) != 0
                && item.TypeDefinition.IsNull
            )
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Marks the session as outdated. Calling it more than once has no further effect.</summary>
    internal void MarkOutdated(string reason)
    {
        if (Interlocked.Exchange(ref _isOutdated, 1) != 0)
        {
            return;
        }

        _metrics.RecordSessionOutdated(_endpointUrl);
        _logger.LogInformation(
            "OPC UA session to {EndpointUrl} is outdated ({Reason}); its data sources move to a new session.",
            Session.ConfiguredEndpoint?.EndpointUrl,
            reason
        );

        try
        {
            _onOutdated(this);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error while retiring the outdated OPC UA session.");
        }

        try
        {
            // Even if retiring failed: the subscriptions on this session must still move to a new one.
            _outdated.Cancel();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error while notifying the users of the outdated OPC UA session.");
        }
    }

    /// <summary>Stops watching the session. Call before closing it.</summary>
    public void Detach()
    {
        Session.SessionGenerationChanged -= OnSessionGenerationChanged;
        _detached.Cancel();

        if (_modelChange is not null)
        {
            _modelChange.ModelChanged -= OnModelChanged;
        }
    }

    private void OnSessionGenerationChanged(object? sender, SessionGenerationChangedEventArgs e)
    {
        // The first server session of this client session is no change.
        if (e.PreviousSessionId.IsNull)
        {
            return;
        }

        _metrics.RecordServerSessionChange(_endpointUrl);
        _ = CheckModelAfterSessionChangeAsync(e.Generation);
    }

    /// <summary>
    /// Keeps the session if the server's namespace table and the loaded data types are unchanged, loading data
    /// types added meanwhile; otherwise marks it outdated. Errors also mark it outdated.
    /// </summary>
    private async Task CheckModelAfterSessionChangeAsync(long generation)
    {
        CancellationToken detached = _detached.Token;

        try
        {
            await _modelCheck.WaitAsync(detached);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            if (IsOutdated)
            {
                return;
            }

            ServerModelSnapshot? snapshot = _snapshot;

            if (snapshot is null)
            {
                MarkOutdated(
                    $"server session replaced (generation {generation}) and its model at connect is unknown"
                );

                return;
            }

            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(detached);
            timeout.CancelAfter(ModelCheckTimeout);

            ServerModelSnapshot current = await ServerModelSnapshot.ReadAsync(
                Session,
                [.. snapshot.DataTypeDefinitions.Keys],
                timeout.Token
            );

            if (snapshot.FindDifference(current) is { } difference)
            {
                MarkOutdated($"server session replaced (generation {generation}) and {difference}");

                return;
            }

            IReadOnlyCollection<NodeId> added = await ServerModelSnapshot.LoadComplexTypesAsync(
                Session,
                timeout.Token
            );
            _snapshot = await snapshot.AddDataTypesAsync(Session, added, timeout.Token);

            _logger.LogInformation(
                "OPC UA server session to {EndpointUrl} was replaced (generation {Generation}) without changes to "
                    + "its namespaces or data types; keeping the session ({AddedCount} data types added).",
                Session.ConfiguredEndpoint?.EndpointUrl,
                generation,
                added.Count
            );
        }
        catch (OperationCanceledException) when (detached.IsCancellationRequested)
        {
            // The session is being closed.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not compare the model of the OPC UA server after a session change.");
            MarkOutdated(
                $"server session replaced (generation {generation}) and its model could not be compared: {ex.Message}"
            );
        }
        finally
        {
            _modelCheck.Release();
        }
    }

    private void OnModelChanged(object? sender, ModelChangedEventArgs e)
    {
        if (IsStructuralChange(e))
        {
            MarkOutdated("server reported a change of data types or namespaces");
        }
    }
}
