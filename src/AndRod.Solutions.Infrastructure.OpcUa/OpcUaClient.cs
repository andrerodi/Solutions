using System.Text;
using AndRod.Solutions.Domain.DataSources.OpcUa;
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
/// <see cref="ManagedSession"/>s, which reconnect on their own after a connection loss.
/// </remarks>
internal sealed class OpcUaClient : IAsyncDisposable
{
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(5);

    private readonly IManagedSessionFactory _sessionFactory;
    private readonly ILogger<OpcUaClient> _logger;
    private readonly SharedSessionPool<OpcUaSessionKey, ManagedSession> _sessions;

    public OpcUaClient(IManagedSessionFactory sessionFactory, ILogger<OpcUaClient> logger)
    {
        ArgumentNullException.ThrowIfNull(sessionFactory);
        ArgumentNullException.ThrowIfNull(logger);

        _sessionFactory = sessionFactory;
        _logger = logger;
        _sessions = new SharedSessionPool<OpcUaSessionKey, ManagedSession>(
            CloseSessionAsync,
            logger
        );
    }

    /// <summary>The number of open (or opening) sessions.</summary>
    public int SessionCount => _sessions.Count;

    /// <summary>
    /// Returns a lease on the session for the server of <paramref name="configuration"/>, opening a new one
    /// only if no data source is connected to that server yet. Dispose the lease to release the session.
    /// </summary>
    /// <exception cref="ServiceResultException">The server cannot be reached or rejects the login.</exception>
    public Task<SharedSessionPool<OpcUaSessionKey, ManagedSession>.Lease> AcquireSessionAsync(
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

    private async Task<ManagedSession> ConnectAsync(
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

        ManagedSession session = await _sessionFactory.ConnectAsync(
            endpoint,
            builder =>
                builder
                    .UseEndpoint(key.EndpointUrl, key.SecurityMode, key.SecurityPolicyUri)
                    .WithSessionName($"AndRod.Solutions {key.EndpointUrl}")
                    .WithUserIdentity(CreateIdentity(key, password))
                    .WithLoadComplexTypes(true),
            cancellationToken
        );

        _logger.LogInformation("Opened OPC UA session to {Session}.", key);

        return session;
    }

    private static UserIdentity CreateIdentity(OpcUaSessionKey key, string password)
    {
        return key.IsAnonymous
            ? new UserIdentity()
            : new UserIdentity(key.UserName, Encoding.UTF8.GetBytes(password));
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