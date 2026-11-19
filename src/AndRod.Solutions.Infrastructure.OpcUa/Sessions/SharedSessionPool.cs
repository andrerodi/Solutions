using Microsoft.Extensions.Logging;

namespace AndRod.Solutions.Infrastructure.OpcUa.Sessions;

/// <summary>
/// Shares one session per key between any number of users and closes it when the last user releases it.
/// </summary>
/// <remarks>
/// <para>
/// Only the first <see cref="AcquireAsync"/> for a key connects. Every later call for the same key, including
/// calls made while that first connect is still running, waits for and gets the same session.
/// </para>
/// <para>
/// Each <see cref="AcquireAsync"/> returns a <see cref="Lease"/>; disposing it releases the session. When the
/// last lease of a key is released, the session is closed and removed, so the next acquire connects again.
/// A failed connect is never cached: the next acquire for that key tries again.
/// </para>
/// <para>
/// <see cref="Retire"/> takes a session out of the pool while it is still leased: the next acquire connects a
/// new session, and the retired one is closed once its last lease is released. A session for which the
/// <c>isOutdated</c> predicate returns <c>true</c> is retired the same way on the next acquire, so a session
/// whose <see cref="Retire"/> was missed (e.g. it became outdated while still connecting) is not handed out forever.
/// </para>
/// <para>
/// The connect is not bound to the token of the caller that started it, so one caller giving up does not
/// abort the connect for the others. It is only cancelled once nobody is waiting for it anymore.
/// </para>
/// <para>
/// Generic over the session type so the sharing logic can be tested without an OPC UA server.
/// </para>
/// </remarks>
internal sealed class SharedSessionPool<TKey, TSession> : IAsyncDisposable
    where TKey : notnull
    where TSession : class
{
    private readonly Func<TSession, ValueTask> _closeSession;
    private readonly Func<TSession, bool> _isOutdated;
    private readonly ILogger _logger;
    private readonly Lock _lock = new();
    private readonly Dictionary<TKey, Entry> _entries = [];

    /// <summary>Retired entries that are still leased, so <see cref="DisposeAsync"/> can close them too.</summary>
    private readonly HashSet<Entry> _retired = [];
    private bool _disposed;

    /// <param name="closeSession">Closes and disposes a session that is no longer used.</param>
    /// <param name="isOutdated">
    /// Whether a connected session must no longer be handed out; checked on every acquire. Defaults to never.
    /// </param>
    public SharedSessionPool(
        Func<TSession, ValueTask> closeSession,
        ILogger logger,
        Func<TSession, bool>? isOutdated = null
    )
    {
        ArgumentNullException.ThrowIfNull(closeSession);
        ArgumentNullException.ThrowIfNull(logger);

        _closeSession = closeSession;
        _logger = logger;
        _isOutdated = isOutdated ?? (static _ => false);
    }

    /// <summary>The number of keys that currently have a session (connected or still connecting).</summary>
    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>The number of leases currently held for <paramref name="key"/>.</summary>
    public int LeaseCount(TKey key)
    {
        lock (_lock)
        {
            return _entries.TryGetValue(key, out Entry? entry) ? entry.RefCount : 0;
        }
    }

    /// <summary>
    /// Returns a lease on the session for <paramref name="key"/>, connecting with <paramref name="connect"/>
    /// only if there is no session for that key yet.
    /// </summary>
    /// <param name="connect">
    /// Opens a new session. Only called if no session for <paramref name="key"/> exists or is connecting.
    /// </param>
    /// <param name="cancellationToken">Stops waiting for the session. Does not abort a connect others wait for.</param>
    /// <exception cref="ObjectDisposedException">The pool has been disposed.</exception>
    /// <remarks>Rethrows the exception of <paramref name="connect"/> if connecting fails.</remarks>
    public async Task<Lease> AcquireAsync(
        TKey key,
        Func<CancellationToken, Task<TSession>> connect,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(connect);

        Entry entry;

        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            bool found = _entries.TryGetValue(key, out entry!);

            if (found && entry.Session.IsCompletedSuccessfully && _isOutdated(entry.Session.Result))
            {
                // Still leased (entries without leases are removed), so it is closed when the last lease goes.
                _entries.Remove(key);
                _retired.Add(entry);
                found = false;
            }

            if (!found || entry.Session.IsFaulted || entry.Session.IsCanceled)
            {
                // A failed entry stays in the map until its last waiter releases it; replace it so this
                // caller retries instead of getting the old failure. The old waiters still release the old entry.
                entry = new Entry(key);
                // Task.Run: the connect must not run (even its synchronous part) while holding the lock.
                entry.Session = Task.Run(() => connect(entry.Abort.Token), CancellationToken.None);
                _entries[key] = entry;
            }

            entry.RefCount++;
        }

        try
        {
            TSession session = await entry.Session.WaitAsync(cancellationToken).ConfigureAwait(false);

            return new Lease(this, entry, session);
        }
        catch
        {
            await ReleaseAsync(entry).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Takes <paramref name="session"/> out of the pool, so the next <see cref="AcquireAsync"/> for
    /// <paramref name="key"/> connects a new session. Existing leases keep working; the retired session is closed
    /// when the last of them is released.
    /// </summary>
    /// <returns><c>false</c> if <paramref name="session"/> is not the current session of <paramref name="key"/>.</returns>
    public bool Retire(TKey key, TSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        lock (_lock)
        {
            if (
                _disposed
                || !_entries.TryGetValue(key, out Entry? entry)
                || !entry.Session.IsCompletedSuccessfully
                || !ReferenceEquals(entry.Session.Result, session)
            )
            {
                return false;
            }

            _entries.Remove(key);
            _retired.Add(entry);

            return true;
        }
    }

    /// <summary>Closes all sessions, even those still leased. Leases released afterwards do nothing.</summary>
    public async ValueTask DisposeAsync()
    {
        Entry[] entries;

        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            entries = [.. _entries.Values, .. _retired];
            _entries.Clear();
            _retired.Clear();
        }

        foreach (Entry entry in entries)
        {
            await CloseAsync(entry).ConfigureAwait(false);
        }
    }

    private async ValueTask ReleaseAsync(Entry entry)
    {
        lock (_lock)
        {
            entry.RefCount--;

            if (entry.RefCount > 0)
            {
                return;
            }

            // Only remove the entry if it was not already replaced (after a failed connect or retire) or
            // cleared (dispose).
            if (_entries.TryGetValue(entry.Key, out Entry? current) && ReferenceEquals(current, entry))
            {
                _entries.Remove(entry.Key);
            }

            _retired.Remove(entry);
        }

        await CloseAsync(entry).ConfigureAwait(false);
    }

    private async ValueTask CloseAsync(Entry entry)
    {
        if (Interlocked.Exchange(ref entry.Closed, 1) != 0)
        {
            return;
        }

        TSession session;

        try
        {
            // Aborts a connect that is still running; has no effect on an open session.
            await entry.Abort.CancelAsync().ConfigureAwait(false);
            session = await entry.Session.ConfigureAwait(false);
        }
        catch
        {
            // The connect failed or was aborted, so there is no session to close.
            return;
        }
        finally
        {
            entry.Abort.Dispose();
        }

        try
        {
            await _closeSession(session).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error while closing the shared session for {Key}.", entry.Key);
        }
    }

    internal sealed class Entry(TKey key)
    {
        public TKey Key { get; } = key;

        /// <summary>Cancelled when nobody needs the session anymore, to abort a connect that is still running.</summary>
        public CancellationTokenSource Abort { get; } = new();

        public Task<TSession> Session { get; set; } = null!;

        /// <summary>Guarded by the pool lock.</summary>
        public int RefCount { get; set; }

        /// <summary>1 once the session was closed; set with <see cref="Interlocked"/>.</summary>
        public int Closed;
    }

    /// <summary>
    /// A claim on a shared session. Dispose it when done; the session is closed once all leases are disposed.
    /// </summary>
    public sealed class Lease : IAsyncDisposable
    {
        private readonly SharedSessionPool<TKey, TSession> _pool;
        private readonly Entry _entry;
        private int _released;

        internal Lease(SharedSessionPool<TKey, TSession> pool, Entry entry, TSession session)
        {
            _pool = pool;
            _entry = entry;
            Session = session;
        }

        /// <summary>The shared session. Do not close or dispose it; dispose the lease instead.</summary>
        public TSession Session { get; }

        /// <summary>Releases the session. Calling it more than once has no further effect.</summary>
        public ValueTask DisposeAsync()
        {
            return Interlocked.Exchange(ref _released, 1) == 0
                ? _pool.ReleaseAsync(_entry)
                : ValueTask.CompletedTask;
        }
    }
}
