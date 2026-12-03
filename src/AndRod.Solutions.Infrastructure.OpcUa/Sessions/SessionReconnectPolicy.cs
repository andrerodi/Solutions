using Opc.Ua;
using Opc.Ua.Client;

namespace AndRod.Solutions.Infrastructure.OpcUa.Sessions;

/// <summary>
/// The reconnect policy of a shared session: does not retry the initial connect, and afterwards reconnects like
/// <paramref name="inner"/> until the server rejects the login.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="ManagedSession"/> applies its reconnect policy to the initial connect too, so without this a
/// connect to a server that is down, or that rejects the login, would never return. A connector reports the
/// failure as <c>Unavailable</c> instead, and its caller decides when to try again.
/// </para>
/// <para>
/// A rejected login closes <paramref name="loginGate"/>. The policy only learns of it after the session's own
/// channel recovery gave up, so the gate also limits the logins before (see <see cref="OpcUaSession"/>).
/// </para>
/// </remarks>
internal sealed class SessionReconnectPolicy(IReconnectPolicy inner, LoginGate loginGate) : IReconnectPolicy
{
    private int _connected;

    private bool IsConnected => Volatile.Read(ref _connected) != 0;

    /// <summary>
    /// The policy to reconnect with: like the library's default, but without a time limit, which would leave the
    /// session disconnected for good after an outage longer than 5 minutes.
    /// </summary>
    public static IReconnectPolicy CreateDefaultInner() =>
        new ReconnectPolicy(new ReconnectPolicyOptions { MaxTotalReconnectTime = Timeout.InfiniteTimeSpan });

    /// <summary>Whether <paramref name="status"/> means the server rejected the user identity.</summary>
    public static bool IsLoginRejected(StatusCode status)
    {
        uint code = status.CodeBits;

        return code == StatusCodes.BadUserAccessDenied.CodeBits
            || code == StatusCodes.BadIdentityTokenInvalid.CodeBits
            || code == StatusCodes.BadIdentityTokenRejected.CodeBits;
    }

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
        if (!IsConnected)
        {
            // Stop: a null delay ends the reconnect cycle.
            delay = null;

            return true;
        }

        if (IsLoginRejected(lastStatus))
        {
            // Unless the gate itself refused the login: that would keep it closed for good.
            if (!loginGate.IsClosed)
            {
                loginGate.Rejected(lastStatus);
            }

            delay = null;

            return true;
        }

        return inner.TryGetNextDelay(attempt, lastStatus, serverRetryAfter, out delay, ct);
    }

    public void Reset()
    {
        inner.Reset();
    }
}
