using Opc.Ua;
using Opc.Ua.Client;

namespace AndRod.Solutions.Infrastructure.OpcUa.Sessions;

/// <summary>
/// A reconnect policy that does not retry the initial connect, and afterwards reconnects like
/// <paramref name="inner"/>.
/// </summary>
/// <remarks>
/// <see cref="ManagedSession"/> applies its reconnect policy to the initial connect too, so without this a
/// connect to a server that is down, or that rejects the login, would never return. Retrying a rejected login is
/// also harmful: servers lock the client out after a few failed attempts. A connector reports the failure as
/// <c>Unavailable</c> instead, and its caller decides when to try again.
/// </remarks>
internal sealed class InitialConnectFailFastPolicy(IReconnectPolicy inner) : IReconnectPolicy
{
    private int _connected;

    private bool IsConnected => Volatile.Read(ref _connected) != 0;

    /// <summary>Call once the initial connect succeeded; from then on lost connections are retried.</summary>
    public void MarkConnected()
    {
        Volatile.Write(ref _connected, 1);
    }

    public TimeSpan? GetNextDelay(int attempt, CancellationToken ct)
    {
        return IsConnected ? inner.GetNextDelay(attempt, ct) : null;
    }

    public bool TryGetNextDelay(
        int attempt,
        StatusCode lastStatus,
        TimeSpan? serverRetryAfter,
        out TimeSpan? delay,
        CancellationToken ct
    )
    {
        if (IsConnected)
        {
            return inner.TryGetNextDelay(attempt, lastStatus, serverRetryAfter, out delay, ct);
        }

        // No adaptive delay: the caller falls back to GetNextDelay, which stops.
        delay = null;

        return false;
    }

    public void Reset()
    {
        inner.Reset();
    }
}
