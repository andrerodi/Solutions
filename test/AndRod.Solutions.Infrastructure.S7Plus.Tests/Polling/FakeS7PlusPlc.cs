using System.Collections.Concurrent;
using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Infrastructure.S7Plus.Plc;
using AndRod.Solutions.Infrastructure.S7Plus.Values;
using S7CommPlusDriver;

namespace AndRod.Solutions.Infrastructure.S7Plus.Tests.Polling;

/// <summary>
/// An in-memory PLC: a symbol tree and leaf values set by the test. Counts what is read, can delay reads in fake time,
/// hold one read until released, or fail; and records whether two callers ever used it at the same time.
/// </summary>
internal sealed class FakeS7PlusPlc(TimeProvider time) : IS7PlusPlc
{
    private int _callers;
    private int _maxCallers;
    private Hold? _hold;
    private Hold? _markerHold;
    private bool _connected;
    private long _connects;

    /// <summary>The resolvable nodes by symbol path.</summary>
    public ConcurrentDictionary<string, S7PlusNode> Tree { get; } = new(StringComparer.Ordinal);

    public ConcurrentDictionary<string, LeafValue> Values { get; } = new(StringComparer.Ordinal);

    /// <summary>The paths of every completed <see cref="ReadAsync"/>, in order.</summary>
    public ConcurrentQueue<string[]> Reads { get; } = new();

    /// <summary>How long a read takes, in the fake time of the provider.</summary>
    public TimeSpan ReadDuration { get; set; }

    /// <summary>Released when a read starts, after its fake-time delay is scheduled.</summary>
    public SemaphoreSlim ReadStarted { get; } = new(0);

    public Exception? ReadFailure { get; set; }

    public Exception? ConnectFailure { get; set; }

    public string Marker { get; set; } = "marker-1";

    /// <summary>Setting it from false to true counts as a (re)connect, like the driver's state change event.</summary>
    public bool IsConnected
    {
        get => Volatile.Read(ref _connected);
        set
        {
            if (value && !Interlocked.Exchange(ref _connected, true))
            {
                Interlocked.Increment(ref _connects);
            }

            Volatile.Write(ref _connected, value);
        }
    }

    public long ConnectCount => Interlocked.Read(ref _connects);

    /// <summary>The driver lost and re-established the connection between two calls, unseen by the poller.</summary>
    public void Reconnect() => Interlocked.Increment(ref _connects);

    public bool IsRunning { get; set; } = true;

    public bool IsDisposed { get; private set; }

    public int ResolveCount;
    public int InvalidateCount;
    public int MarkerReads;
    public int RunningReads;

    /// <summary>The most callers inside the PLC at the same time; the interface allows one.</summary>
    public int MaxConcurrentCalls => Volatile.Read(ref _maxCallers);

    public int LeafReads(string path) => Reads.Sum(read => read.Count(p => p == path));

    public void AddLeaf(string path, object? value)
    {
        Tree[path] = Leaf(path);
        Values[path] = LeafValue.Ok(value);
    }

    /// <summary>A structure at <paramref name="path"/> whose fields are leaves.</summary>
    public void AddStructure(string path, params (string Field, object? Value)[] fields)
    {
        Tree[path] = new S7PlusNode(
            path[(path.LastIndexOf('.') + 1)..],
            path,
            S7PlusNodeKind.Structure,
            [.. fields.Select(field => Leaf($"{path}.{field.Field}"))]
        );

        foreach ((string field, object? value) in fields)
        {
            Values[$"{path}.{field}"] = LeafValue.Ok(value);
        }
    }

    /// <summary>Thrown by every <see cref="GetProgramMarkerAsync"/> while set.</summary>
    public Exception? MarkerFailure { get; set; }

    /// <summary>
    /// The next marker read waits, after <see cref="Hold.Entered"/>, until <see cref="Hold.Release"/> is completed; if
    /// cancelled meanwhile it throws a transient <see cref="S7CommPlusConnectionException"/>, like the driver.
    /// </summary>
    public Hold HoldNextMarkerRead()
    {
        Hold hold = new();
        Volatile.Write(ref _markerHold, hold);

        return hold;
    }

    /// <summary>The next read waits, after <see cref="Hold.Entered"/>, until <see cref="Hold.Release"/> is completed.</summary>
    public Hold HoldNextRead()
    {
        Hold hold = new();
        Volatile.Write(ref _hold, hold);

        return hold;
    }

    public async Task ConnectAsync(CancellationToken ct)
    {
        using Call _ = Enter();
        await Task.Yield();

        if (ConnectFailure is { } failure)
        {
            throw failure;
        }

        IsConnected = true;
    }

    public async Task<S7PlusNode?> ResolveAsync(string symbolPath, CancellationToken ct)
    {
        using Call _ = Enter();
        await Task.Yield();
        Interlocked.Increment(ref ResolveCount);

        return Tree.GetValueOrDefault(symbolPath);
    }

    /// <summary>Leaf paths resolved to tags (until invalidated); <see cref="ReadAsync"/> reads only these.</summary>
    public ConcurrentDictionary<string, bool> ResolvedTags { get; } = new(StringComparer.Ordinal);

    public int TagResolveCount;

    /// <summary>Thrown by the next <see cref="ResolveTagsAsync"/>, then cleared.</summary>
    public Exception? TagResolveFailure { get; set; }

    public async Task<IReadOnlySet<string>> ResolveTagsAsync(
        IReadOnlyCollection<string> leafPaths,
        CancellationToken ct
    )
    {
        using Call _ = Enter();
        await Task.Yield();
        Interlocked.Increment(ref TagResolveCount);

        if (TagResolveFailure is { } failure)
        {
            TagResolveFailure = null;
            throw failure;
        }

        HashSet<string> unknown = new(StringComparer.Ordinal);

        foreach (string path in leafPaths)
        {
            if (Values.ContainsKey(path))
            {
                ResolvedTags[path] = true;
            }
            else
            {
                unknown.Add(path);
            }
        }

        return unknown;
    }

    public async Task<IReadOnlyDictionary<string, LeafValue>> ReadAsync(
        IReadOnlyCollection<string> leafPaths,
        CancellationToken ct
    )
    {
        using Call _ = Enter();

        // Scheduled before ReadStarted is released, so a test that advances the time right after sees it fire.
        Task delay = ReadDuration > TimeSpan.Zero ? Task.Delay(ReadDuration, time, ct) : Task.CompletedTask;
        ReadStarted.Release();

        if (Interlocked.Exchange(ref _hold, null) is { } hold)
        {
            hold.Entered.TrySetResult();
            await hold.Release.Task.WaitAsync(ct);
        }

        await delay;
        await Task.Yield();

        if (ReadFailure is { } failure)
        {
            throw failure;
        }

        string[] paths = [.. leafPaths.Distinct(StringComparer.Ordinal)];
        Reads.Enqueue(paths);

        return paths.ToDictionary(
            path => path,
            path =>
                !IsConnected ? LeafValue.Bad("error: not connected")
                : !ResolvedTags.ContainsKey(path) ? LeafValue.Bad("unknown symbol")
                : Values.TryGetValue(path, out LeafValue? value) ? value
                : LeafValue.Bad("unknown symbol"),
            StringComparer.Ordinal
        );
    }

    public async Task<string> GetProgramMarkerAsync(CancellationToken ct)
    {
        using Call _ = Enter();
        await Task.Yield();
        Interlocked.Increment(ref MarkerReads);

        if (MarkerFailure is { } failure)
        {
            throw failure;
        }

        if (Interlocked.Exchange(ref _markerHold, null) is { } hold)
        {
            hold.Entered.TrySetResult();

            try
            {
                await hold.Release.Task.WaitAsync(ct);
            }
            catch (OperationCanceledException exception)
            {
                // As the driver does: a cancelled wait comes out as a transient driver failure.
                throw new S7CommPlusConnectionException("GetPlcStructureXml", "x", 1, true, "cancelled", exception);
            }
        }

        return Marker;
    }

    public async Task InvalidateSymbolsAsync(CancellationToken ct)
    {
        using Call _ = Enter();
        await Task.Yield();
        Interlocked.Increment(ref InvalidateCount);
        ResolvedTags.Clear();
    }

    public async Task<bool> IsRunningAsync(CancellationToken ct)
    {
        using Call _ = Enter();
        await Task.Yield();
        Interlocked.Increment(ref RunningReads);

        return IsRunning;
    }

    public Task<DataSourceBrowseResult> BrowseAsync(int maxNodes, CancellationToken ct) =>
        throw new NotSupportedException();

    public ValueTask DisposeAsync()
    {
        using Call _ = Enter();
        IsDisposed = true;

        return ValueTask.CompletedTask;
    }

    private static S7PlusNode Leaf(string path) =>
        new(path[(path.LastIndexOf('.') + 1)..], path, S7PlusNodeKind.Leaf, []);

    private Call Enter()
    {
        int callers = Interlocked.Increment(ref _callers);
        int max;

        while (callers > (max = Volatile.Read(ref _maxCallers)))
        {
            Interlocked.CompareExchange(ref _maxCallers, callers, max);
        }

        return new Call(this);
    }

    private readonly struct Call(FakeS7PlusPlc plc) : IDisposable
    {
        public void Dispose() => Interlocked.Decrement(ref plc._callers);
    }

    internal sealed class Hold
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
