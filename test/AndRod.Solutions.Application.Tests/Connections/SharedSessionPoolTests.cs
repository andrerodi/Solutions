using AndRod.Solutions.Application.Connections;
using Microsoft.Extensions.Logging.Abstractions;

namespace AndRod.Solutions.Application.Tests.Connections;

public class SharedSessionPoolTests
{
    private sealed class FakeSession(string key)
    {
        public string Key { get; } = key;
        public int CloseCount { get; set; }
        public bool IsOutdated { get; set; }
    }

    private readonly List<FakeSession> _closed = [];
    private int _connectCount;

    private SharedSessionPool<string, FakeSession> CreatePool()
    {
        return new SharedSessionPool<string, FakeSession>(
            session =>
            {
                session.CloseCount++;
                lock (_closed)
                {
                    _closed.Add(session);
                }

                return ValueTask.CompletedTask;
            },
            NullLogger.Instance,
            session => session.IsOutdated
        );
    }

    private Func<CancellationToken, Task<FakeSession>> Connect(string key)
    {
        return _ =>
        {
            Interlocked.Increment(ref _connectCount);
            return Task.FromResult(new FakeSession(key));
        };
    }

    [Fact]
    public async Task AcquireAsync_SameKey_ConnectsOnceAndSharesSession()
    {
        await using SharedSessionPool<string, FakeSession> pool = CreatePool();

        await using var first = await pool.AcquireAsync(
            "server-a",
            Connect("server-a"),
            TestContext.Current.CancellationToken
        );
        await using var second = await pool.AcquireAsync(
            "server-a",
            Connect("server-a"),
            TestContext.Current.CancellationToken
        );

        Assert.Same(first.Session, second.Session);
        Assert.Equal(1, _connectCount);
        Assert.Equal(1, pool.Count);
        Assert.Equal(2, pool.LeaseCount("server-a"));
    }

    [Fact]
    public async Task AcquireAsync_DifferentKeys_ConnectsEach()
    {
        await using SharedSessionPool<string, FakeSession> pool = CreatePool();

        await using var a = await pool.AcquireAsync(
            "server-a",
            Connect("server-a"),
            TestContext.Current.CancellationToken
        );
        await using var b = await pool.AcquireAsync(
            "server-b",
            Connect("server-b"),
            TestContext.Current.CancellationToken
        );

        Assert.NotSame(a.Session, b.Session);
        Assert.Equal(2, _connectCount);
        Assert.Equal(2, pool.Count);
    }

    [Fact]
    public async Task AcquireAsync_ConcurrentCallsWhileConnecting_ConnectOnce()
    {
        await using SharedSessionPool<string, FakeSession> pool = CreatePool();
        TaskCompletionSource<FakeSession> connecting = new();
        Func<CancellationToken, Task<FakeSession>> slowConnect = _ =>
        {
            Interlocked.Increment(ref _connectCount);
            return connecting.Task;
        };

        Task<SharedSessionPool<string, FakeSession>.Lease>[] acquires =
        [
            .. Enumerable
                .Range(0, 10)
                .Select(_ => pool.AcquireAsync("server-a", slowConnect, TestContext.Current.CancellationToken)),
        ];
        connecting.SetResult(new FakeSession("server-a"));
        SharedSessionPool<string, FakeSession>.Lease[] leases = await Task.WhenAll(acquires);

        Assert.Equal(1, _connectCount);
        Assert.All(leases, lease => Assert.Same(leases[0].Session, lease.Session));

        foreach (var lease in leases)
        {
            await lease.DisposeAsync();
        }
    }

    [Fact]
    public async Task Release_NotLastLease_KeepsSessionOpen()
    {
        await using SharedSessionPool<string, FakeSession> pool = CreatePool();
        var first = await pool.AcquireAsync("server-a", Connect("server-a"), TestContext.Current.CancellationToken);
        await using var second = await pool.AcquireAsync(
            "server-a",
            Connect("server-a"),
            TestContext.Current.CancellationToken
        );

        await first.DisposeAsync();

        Assert.Empty(_closed);
        Assert.Equal(1, pool.LeaseCount("server-a"));
    }

    [Fact]
    public async Task Release_LastLease_ClosesSessionOnce()
    {
        await using SharedSessionPool<string, FakeSession> pool = CreatePool();
        var first = await pool.AcquireAsync("server-a", Connect("server-a"), TestContext.Current.CancellationToken);
        var second = await pool.AcquireAsync("server-a", Connect("server-a"), TestContext.Current.CancellationToken);

        await first.DisposeAsync();
        await second.DisposeAsync();
        await second.DisposeAsync(); // releasing twice must not close twice

        FakeSession closed = Assert.Single(_closed);
        Assert.Same(first.Session, closed);
        Assert.Equal(1, closed.CloseCount);
        Assert.Equal(0, pool.Count);
    }

    [Fact]
    public async Task AcquireAsync_AfterLastRelease_ConnectsNewSession()
    {
        await using SharedSessionPool<string, FakeSession> pool = CreatePool();
        var first = await pool.AcquireAsync("server-a", Connect("server-a"), TestContext.Current.CancellationToken);
        await first.DisposeAsync();

        await using var second = await pool.AcquireAsync(
            "server-a",
            Connect("server-a"),
            TestContext.Current.CancellationToken
        );

        Assert.NotSame(first.Session, second.Session);
        Assert.Equal(2, _connectCount);
    }

    [Fact]
    public async Task AcquireAsync_ConnectFails_ThrowsAndNextAcquireRetries()
    {
        await using SharedSessionPool<string, FakeSession> pool = CreatePool();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            pool.AcquireAsync(
                "server-a",
                _ => throw new InvalidOperationException("unreachable"),
                TestContext.Current.CancellationToken
            )
        );
        Assert.Equal(0, pool.Count);

        await using var lease = await pool.AcquireAsync(
            "server-a",
            Connect("server-a"),
            TestContext.Current.CancellationToken
        );
        Assert.Equal("server-a", lease.Session.Key);
    }

    [Fact]
    public async Task AcquireAsync_OneWaiterCancels_ConnectContinuesForOthers()
    {
        await using SharedSessionPool<string, FakeSession> pool = CreatePool();
        TaskCompletionSource<FakeSession> connecting = new();
        CancellationToken connectToken = default;
        Func<CancellationToken, Task<FakeSession>> slowConnect = ct =>
        {
            connectToken = ct;
            return connecting.Task;
        };
        using CancellationTokenSource impatient = new();

        Task<SharedSessionPool<string, FakeSession>.Lease> cancelled = pool.AcquireAsync(
            "server-a",
            slowConnect,
            impatient.Token
        );
        Task<SharedSessionPool<string, FakeSession>.Lease> patient = pool.AcquireAsync(
            "server-a",
            slowConnect,
            TestContext.Current.CancellationToken
        );
        await impatient.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        Assert.False(connectToken.IsCancellationRequested);

        connecting.SetResult(new FakeSession("server-a"));
        await using var lease = await patient;
        Assert.Equal(1, pool.LeaseCount("server-a"));
        Assert.Empty(_closed);
    }

    [Fact]
    public async Task AcquireAsync_OnlyWaiterCancels_AbortsConnect()
    {
        await using SharedSessionPool<string, FakeSession> pool = CreatePool();
        TaskCompletionSource<FakeSession> connecting = new();
        CancellationToken connectToken = default;
        using CancellationTokenSource cts = new();

        Task<SharedSessionPool<string, FakeSession>.Lease> acquire = pool.AcquireAsync(
            "server-a",
            ct =>
            {
                connectToken = ct;
                ct.Register(() => connecting.TrySetCanceled(ct));
                return connecting.Task;
            },
            cts.Token
        );
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => acquire);
        Assert.True(connectToken.IsCancellationRequested);
        Assert.Equal(0, pool.Count);
    }

    [Fact]
    public async Task DisposeAsync_ClosesOpenSessionsAndRejectsNewAcquires()
    {
        SharedSessionPool<string, FakeSession> pool = CreatePool();
        var lease = await pool.AcquireAsync("server-a", Connect("server-a"), TestContext.Current.CancellationToken);

        await pool.DisposeAsync();
        await lease.DisposeAsync(); // late release must not close again

        Assert.Equal(1, Assert.Single(_closed).CloseCount);
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            pool.AcquireAsync("server-a", Connect("server-a"), TestContext.Current.CancellationToken)
        );
    }

    [Fact]
    public async Task Retire_NextAcquireConnectsNewSessionWhileOldStaysOpen()
    {
        await using SharedSessionPool<string, FakeSession> pool = CreatePool();
        await using var old = await pool.AcquireAsync(
            "server-a",
            Connect("server-a"),
            TestContext.Current.CancellationToken
        );

        Assert.True(pool.Retire("server-a", old.Session));
        await using var renewed = await pool.AcquireAsync(
            "server-a",
            Connect("server-a"),
            TestContext.Current.CancellationToken
        );

        Assert.NotSame(old.Session, renewed.Session);
        Assert.Equal(2, _connectCount);
        Assert.Equal(0, old.Session.CloseCount);
        Assert.Equal(1, pool.LeaseCount("server-a"));
    }

    [Fact]
    public async Task Retire_LastLeaseOfRetiredSessionReleased_ClosesItOnce()
    {
        await using SharedSessionPool<string, FakeSession> pool = CreatePool();
        var old = await pool.AcquireAsync("server-a", Connect("server-a"), TestContext.Current.CancellationToken);
        pool.Retire("server-a", old.Session);
        await using var renewed = await pool.AcquireAsync(
            "server-a",
            Connect("server-a"),
            TestContext.Current.CancellationToken
        );

        await old.DisposeAsync();

        Assert.Equal(1, old.Session.CloseCount);
        Assert.Equal(0, renewed.Session.CloseCount);
        Assert.Equal(1, pool.Count);
    }

    [Fact]
    public async Task Retire_NotTheCurrentSession_ReturnsFalse()
    {
        await using SharedSessionPool<string, FakeSession> pool = CreatePool();
        await using var current = await pool.AcquireAsync(
            "server-a",
            Connect("server-a"),
            TestContext.Current.CancellationToken
        );

        Assert.False(pool.Retire("server-a", new FakeSession("server-a")));
        Assert.False(pool.Retire("server-b", current.Session));

        await using var again = await pool.AcquireAsync(
            "server-a",
            Connect("server-a"),
            TestContext.Current.CancellationToken
        );
        Assert.Same(current.Session, again.Session);
    }

    [Fact]
    public async Task Retire_Twice_SecondReturnsFalse()
    {
        await using SharedSessionPool<string, FakeSession> pool = CreatePool();
        await using var lease = await pool.AcquireAsync(
            "server-a",
            Connect("server-a"),
            TestContext.Current.CancellationToken
        );

        Assert.True(pool.Retire("server-a", lease.Session));
        Assert.False(pool.Retire("server-a", lease.Session));
    }

    [Fact]
    public async Task AcquireAsync_OutdatedSessionNotRetired_ConnectsNewAndClosesOldWithItsLastLease()
    {
        await using SharedSessionPool<string, FakeSession> pool = CreatePool();
        var old = await pool.AcquireAsync("server-a", Connect("server-a"), TestContext.Current.CancellationToken);
        old.Session.IsOutdated = true; // without Retire, e.g. it became outdated while still connecting

        await using var renewed = await pool.AcquireAsync(
            "server-a",
            Connect("server-a"),
            TestContext.Current.CancellationToken
        );

        Assert.NotSame(old.Session, renewed.Session);
        Assert.Equal(0, old.Session.CloseCount);

        await old.DisposeAsync();

        Assert.Equal(1, old.Session.CloseCount);
        Assert.Equal(0, renewed.Session.CloseCount);
        Assert.Equal(1, pool.LeaseCount("server-a"));
    }

    [Fact]
    public async Task DisposeAsync_ClosesRetiredSessionsStillLeased()
    {
        SharedSessionPool<string, FakeSession> pool = CreatePool();
        var old = await pool.AcquireAsync("server-a", Connect("server-a"), TestContext.Current.CancellationToken);
        pool.Retire("server-a", old.Session);

        await pool.DisposeAsync();
        await old.DisposeAsync();

        Assert.Equal(1, old.Session.CloseCount);
    }
}
