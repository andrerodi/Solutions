using Microsoft.Extensions.Logging;
using Opc.Ua;

namespace AndRod.Solutions.Infrastructure.OpcUa.Sessions;

/// <summary>
/// Limits how often the client logs in to a server with the same credentials (one <see cref="OpcUaSessionKey"/>)
/// while the logins fail, so the server does not lock the account out.
/// </summary>
/// <remarks>
/// <para>
/// Once a login is rejected, no login is tried for <paramref name="retryDelay"/>. A connect learns that from the
/// error it fails with. A reconnect of a <see cref="Opc.Ua.Client.ManagedSession"/> does not report why it failed
/// (it retries on its own, reporting a rejected login like a closed channel), so its logins are counted instead:
/// after <see cref="MAX_UNCONFIRMED_LOGINS"/> without reconnecting, the gate closes as if the login was rejected.
/// A server that cannot be reached is not asked for a login, so an outage does not close the gate.
/// </para>
/// <para>Shared by all sessions with the same credentials, also an outdated one that still reconnects.</para>
/// </remarks>
internal sealed class LoginGate(string description, TimeSpan retryDelay, TimeProvider timeProvider, ILogger logger)
{
    /// <summary>
    /// The logins a reconnect may try before it reconnected: two attempts, as each logs in up to twice (to reactivate
    /// the server session, then to create a new one if the server lost it).
    /// </summary>
    internal const int MAX_UNCONFIRMED_LOGINS = 4;

    private readonly Lock _lock = new();
    private int _unconfirmedLogins;
    private DateTimeOffset _closedUntil = DateTimeOffset.MinValue;
    private StatusCode _closedBecause;

    /// <summary>Whether logins are refused at the moment.</summary>
    public bool IsClosed
    {
        get
        {
            lock (_lock)
            {
                return timeProvider.GetUtcNow() < _closedUntil;
            }
        }
    }

    /// <summary>Throws if logins are refused at the moment; call before a connect, which reports its outcome.</summary>
    /// <exception cref="ServiceResultException">The gate is closed.</exception>
    public void ThrowIfClosed()
    {
        lock (_lock)
        {
            if (timeProvider.GetUtcNow() < _closedUntil)
            {
                throw ClosedException();
            }
        }
    }

    /// <summary>
    /// Counts a login of a reconnect, whose outcome is only known once it reconnected (<see cref="Succeeded"/>).
    /// </summary>
    /// <exception cref="ServiceResultException">The gate is closed, or closes because of this login.</exception>
    public void EnterReconnectLogin()
    {
        lock (_lock)
        {
            DateTimeOffset now = timeProvider.GetUtcNow();

            if (now < _closedUntil)
            {
                throw ClosedException();
            }

            if (_unconfirmedLogins >= MAX_UNCONFIRMED_LOGINS)
            {
                int unconfirmed = _unconfirmedLogins;
                Close(now, StatusCodes.BadIdentityTokenRejected);
                logger.LogError(
                    "{Count} logins to OPC UA server {Server} did not reconnect; not logging in again with the same "
                        + "credentials before {RetryAt:u}, in case the server rejects them.",
                    unconfirmed,
                    description,
                    _closedUntil
                );

                throw ClosedException();
            }

            _unconfirmedLogins++;
        }
    }

    /// <summary>A login succeeded: opens the gate and forgets the logins counted so far.</summary>
    public void Succeeded()
    {
        lock (_lock)
        {
            _unconfirmedLogins = 0;
            _closedUntil = DateTimeOffset.MinValue;
        }
    }

    /// <summary>The server rejected a login: closes the gate for the retry delay.</summary>
    public void Rejected(StatusCode status)
    {
        lock (_lock)
        {
            Close(timeProvider.GetUtcNow(), status);
            logger.LogError(
                "OPC UA server {Server} rejected the login ({Status}); not logging in again with the same "
                    + "credentials before {RetryAt:u}.",
                description,
                status,
                _closedUntil
            );
        }
    }

    private void Close(DateTimeOffset now, StatusCode status)
    {
        _closedUntil = now + retryDelay;
        _closedBecause = status;
        // Counted afresh once the gate opens again.
        _unconfirmedLogins = 0;
    }

    private ServiceResultException ClosedException() =>
        new(
            _closedBecause,
            $"Not logging in to OPC UA server {description} before {_closedUntil:u}: a login with the same credentials "
                + $"failed ({_closedBecause}), and retrying could lock the account out."
        );
}
