using System.Diagnostics;
using System.Text;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Application.Connections;
using AndRod.Solutions.Infrastructure.OpcUa.Sessions;
using Microsoft.Extensions.Logging;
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
/// </remarks>
internal sealed class OpcUaClient : IAsyncDisposable
{
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(5);

    private readonly IManagedSessionFactory _sessionFactory;
    private readonly OpcUaMetrics _metrics;
    private readonly ILogger<OpcUaClient> _logger;
    private readonly SharedSessionPool<OpcUaSessionKey, OpcUaSession> _sessions;

    public OpcUaClient(IManagedSessionFactory sessionFactory, OpcUaMetrics metrics, ILogger<OpcUaClient> logger)
    {
        ArgumentNullException.ThrowIfNull(sessionFactory);
        ArgumentNullException.ThrowIfNull(metrics);
        ArgumentNullException.ThrowIfNull(logger);

        _sessionFactory = sessionFactory;
        _metrics = metrics;
        _logger = logger;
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

        return _sessions.AcquireAsync(
            key,
            ct => ConnectAsync(key, password, ct),
            cancellationToken
        );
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
        long started = Stopwatch.GetTimestamp();

        try
        {
            OpcUaSession session = await ConnectCoreAsync(key, password, cancellationToken);
            _metrics.RecordConnect(key.EndpointUrl, Stopwatch.GetElapsedTime(started), error: null);

            return session;
        }
        catch (Exception ex)
        {
            _metrics.RecordConnect(key.EndpointUrl, Stopwatch.GetElapsedTime(started), ex);
            throw;
        }
    }

    private async Task<OpcUaSession> ConnectCoreAsync(
        OpcUaSessionKey key,
        string password,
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
        InitialConnectFailFastPolicy reconnectPolicy = new(new ReconnectPolicy());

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
            _logger
        );
    }

    private static UserIdentity CreateIdentity(OpcUaSessionKey key, string password)
    {
        return key.IsAnonymous
            ? new UserIdentity()
            : new UserIdentity(key.UserName, Encoding.UTF8.GetBytes(password));
    }

    private ValueTask CloseSessionAsync(OpcUaSession opcUaSession)
    {
        opcUaSession.Detach();

        return CloseSessionAsync(opcUaSession.Session);
    }

    private async ValueTask CloseSessionAsync(ManagedSession session)
    {
        _logger.LogInformation(
            "Closing OPC UA session to {EndpointUrl}.",
            session.ConfiguredEndpoint?.EndpointUrl
        );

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
