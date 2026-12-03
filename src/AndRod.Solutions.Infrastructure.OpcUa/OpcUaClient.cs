using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using AndRod.Solutions.Base.Connections;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Infrastructure.OpcUa.Sessions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Opc.Ua;
using Opc.Ua.Client;

namespace AndRod.Solutions.Infrastructure.OpcUa;

/// <summary>
/// Opens OPC UA sessions and shares them between data sources: only the first data source of a server
/// (see <see cref="OpcUaSessionKey"/>) creates a session, every other data source of that server reuses it.
/// The session is closed when the last data source releases it.
/// </summary>
/// <remarks>
/// Registered as a singleton, so all connectors share the same sessions. The sessions are
/// <see cref="ManagedSession"/>s, which reconnect on their own after a connection loss. When a session becomes
/// outdated (see <see cref="OpcUaSession"/>), it is retired: the next acquire for that server opens a new session,
/// and the old one is closed once no data source uses it anymore.
/// <para>
/// A login the server rejected is not tried again with the same credentials for
/// <see cref="OpcUaConnectorOptions.LoginRetryDelay"/> (see <see cref="LoginGate"/>): every route of the server, and
/// the sessions' reconnects, would try it again otherwise, and servers lock the account out after a few failed attempts. Changed credentials are tried at once,
/// as they make another <see cref="OpcUaSessionKey"/>.
/// </para>
/// </remarks>
internal sealed class OpcUaClient : IAsyncDisposable
{
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(5);

    private readonly IManagedSessionFactory _sessionFactory;
    private readonly OpcUaMetrics _metrics;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _loginRetryDelay;
    private readonly ILogger<OpcUaClient> _logger;
    private readonly SharedSessionPool<OpcUaSessionKey, OpcUaSession> _sessions;
    private readonly Func<IReconnectPolicy> _createReconnectPolicy;

    /// <summary>The login gate per server and credentials; kept for the lifetime of the client.</summary>
    private readonly ConcurrentDictionary<OpcUaSessionKey, LoginGate> _loginGates = new();

    public OpcUaClient(
        IManagedSessionFactory sessionFactory,
        OpcUaMetrics metrics,
        IOptions<OpcUaConnectorOptions> options,
        TimeProvider timeProvider,
        ILogger<OpcUaClient> logger
    )
        : this(sessionFactory, metrics, options, timeProvider, logger, SessionReconnectPolicy.CreateDefaultInner) { }

    /// <param name="createReconnectPolicy">
    /// Creates the policy each new session reconnects with, which <see cref="SessionReconnectPolicy"/> wraps.
    /// </param>
    internal OpcUaClient(
        IManagedSessionFactory sessionFactory,
        OpcUaMetrics metrics,
        IOptions<OpcUaConnectorOptions> options,
        TimeProvider timeProvider,
        ILogger<OpcUaClient> logger,
        Func<IReconnectPolicy> createReconnectPolicy
    )
    {
        ArgumentNullException.ThrowIfNull(sessionFactory);
        ArgumentNullException.ThrowIfNull(metrics);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(createReconnectPolicy);

        _sessionFactory = sessionFactory;
        _metrics = metrics;
        _timeProvider = timeProvider;
        _loginRetryDelay = options.Value.LoginRetryDelay;
        _logger = logger;
        _createReconnectPolicy = createReconnectPolicy;
        _sessions = new SharedSessionPool<OpcUaSessionKey, OpcUaSession>(
            CloseSessionAsync,
            logger,
            // Normally retired when it becomes outdated; this catches a session whose retire was missed.
            isOutdated: session => session.IsOutdated
        );
        _metrics.ObserveSessions(() => _sessions.Count);
    }

    /// <summary>
    /// The number of sessions that data sources can acquire, open or still opening. Retired (outdated) sessions are
    /// not counted, even while they stay open until their last data source moves on.
    /// </summary>
    public int SessionCount => _sessions.Count;

    /// <summary>
    /// Returns a lease on the session for the server of <paramref name="configuration"/>, opening a new one
    /// only if no data source is connected to that server yet. Dispose the lease to release the session.
    /// </summary>
    /// <exception cref="ServiceResultException">The server cannot be reached or rejects the login.</exception>
    public Task<SharedSessionPool<OpcUaSessionKey, OpcUaSession>.Lease> AcquireSessionAsync(
        OpcUaDataSourceConfiguration configuration,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(configuration);

        OpcUaSessionKey key = OpcUaSessionKey.From(configuration);
        // Captured for the connect only; the key keeps nothing but a hash of the password.
        string password = configuration.Password.Value;

        return _sessions.AcquireAsync(key, ct => ConnectAsync(key, password, ct), cancellationToken);
    }

    public ValueTask DisposeAsync()
    {
        return _sessions.DisposeAsync();
    }

    private async Task<OpcUaSession> ConnectAsync(
        OpcUaSessionKey key,
        string password,
        CancellationToken cancellationToken
    )
    {
        LoginGate loginGate = _loginGates.GetOrAdd(
            key,
            static (key, client) =>
                new LoginGate(key.ToString(), client._loginRetryDelay, client._timeProvider, client._logger),
            this
        );
        // Not counted as a reconnect login is: the connect reports why it failed.
        loginGate.ThrowIfClosed();

        long started = Stopwatch.GetTimestamp();

        try
        {
            OpcUaSession session = await ConnectCoreAsync(key, password, loginGate, cancellationToken);
            _metrics.RecordConnect(key.EndpointUrl, Stopwatch.GetElapsedTime(started), error: null);

            return session;
        }
        catch (Exception ex)
        {
            _metrics.RecordConnect(key.EndpointUrl, Stopwatch.GetElapsedTime(started), ex);

            if (
                ex is ServiceResultException serviceError
                && SessionReconnectPolicy.IsLoginRejected(serviceError.StatusCode)
            )
            {
                loginGate.Rejected(serviceError.StatusCode);
            }

            throw;
        }
    }

    private async Task<OpcUaSession> ConnectCoreAsync(
        OpcUaSessionKey key,
        string password,
        LoginGate loginGate,
        CancellationToken cancellationToken
    )
    {
        _logger.LogInformation("Opening OPC UA session to {Session}.", key);

        // Placeholder only: the factory requires an endpoint, but the builder's UseEndpoint below replaces it
        // with one that takes its message limits from the application configuration.
        ConfiguredEndpoint endpoint = new(
            null!, // no ConfiguredEndpointCollection
            new EndpointDescription
            {
                EndpointUrl = key.EndpointUrl,
                SecurityMode = key.SecurityMode,
                SecurityPolicyUri = key.SecurityPolicyUri,
            }
        );

        // Fails the connect on its first error instead of retrying until the server comes back.
        SessionReconnectPolicy reconnectPolicy = new(_createReconnectPolicy(), loginGate);

        ManagedSession session = await _sessionFactory.ConnectAsync(
            endpoint,
            builder =>
                builder
                    .UseEndpoint(key.EndpointUrl, key.SecurityMode, key.SecurityPolicyUri)
                    .WithSessionName($"AndRod.Solutions {key.EndpointUrl}")
                    .WithUserIdentity(CreateIdentity(key, password))
                    .WithReconnectPolicy(reconnectPolicy)
                    // Reports changes of the server's types and namespaces; see OpcUaSession.
                    .WithModelChangeTracking(true),
            cancellationToken
        );
        reconnectPolicy.MarkConnected();
        loginGate.Succeeded();

        ServerModelSnapshot? snapshot;

        try
        {
            // Loaded here instead of with WithLoadComplexTypes, to know which types the session relies on.
            IReadOnlyCollection<NodeId> dataTypes = await ServerModelSnapshot.LoadComplexTypesAsync(
                session,
                cancellationToken
            );

            try
            {
                snapshot = await ServerModelSnapshot.ReadAsync(session, dataTypes, cancellationToken);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                // Still usable; every server session change then counts as outdated.
                _logger.LogWarning(ex, "Could not read the model of OPC UA server {Session}.", key);
                snapshot = null;
            }
        }
        catch
        {
            await CloseSessionAsync(session);
            throw;
        }

        _logger.LogInformation("Opened OPC UA session to {Session}.", key);

        return new OpcUaSession(
            session,
            snapshot,
            outdated => _sessions.Retire(key, outdated),
            key.EndpointUrl,
            _metrics,
            loginGate,
            _logger
        );
    }

    private static UserIdentity CreateIdentity(OpcUaSessionKey key, string password)
    {
        return key.IsAnonymous ? new UserIdentity() : new UserIdentity(key.UserName, Encoding.UTF8.GetBytes(password));
    }

    private ValueTask CloseSessionAsync(OpcUaSession opcUaSession)
    {
        opcUaSession.Detach();

        return CloseSessionAsync(opcUaSession.Session);
    }

    private async ValueTask CloseSessionAsync(ManagedSession session)
    {
        _logger.LogInformation("Closing OPC UA session to {EndpointUrl}.", session.ConfiguredEndpoint?.EndpointUrl);

        try
        {
            using CancellationTokenSource timeout = new(CloseTimeout);
            await session.CloseAsync(timeout.Token);
        }
        finally
        {
            await session.DisposeAsync();
        }
    }
}
