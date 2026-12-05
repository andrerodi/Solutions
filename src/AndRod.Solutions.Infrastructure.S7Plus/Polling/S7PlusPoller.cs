using System.Threading.Channels;
using AndRod.Solutions.Domain.DataPoints;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.S7Plus;
using AndRod.Solutions.Infrastructure.S7Plus.Health;
using AndRod.Solutions.Infrastructure.S7Plus.Plc;
using AndRod.Solutions.Infrastructure.S7Plus.Values;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using S7CommPlusDriver;

namespace AndRod.Solutions.Infrastructure.S7Plus.Polling;

/// <summary>A variable of a data source that a poller reads.</summary>
internal sealed record PolledVariable(DataSourceVariable Variable);

/// <summary>A new value or quality of one variable, from one read pass.</summary>
/// <param name="PassStarted">When the pass started reading: the source timestamp (the PLC gives none per value).</param>
/// <param name="PassFinished">When the pass finished: the received timestamp.</param>
internal sealed record VariableUpdate(
    DataSourceVariable Variable,
    object? Value,
    DataQuality Quality,
    DateTimeOffset PassStarted,
    DateTimeOffset PassFinished
);

/// <summary>How the reads of one data source keep up with its intervals; see <see cref="S7PlusPoller.TimingOf"/>.</summary>
/// <param name="LastReadClasses">How each of the kept reads was classified, oldest first; a failed read is Late.</param>
/// <param name="UnknownPaths">Variable paths the PLC has no symbol for.</param>
/// <param name="BadLeaves">Leaves the PLC reported bad in the latest read (item error, unknown tag), with the reason.</param>
/// <param name="LastReadFailure">Why the latest read of the source failed (e.g. "timeout"), or null if it did not.</param>
/// <param name="SinceLastRead">
/// How old the source's values are: the time since its last completed read (or since it was created or the connection
/// came back, if none since), on the monotonic clock.
/// </param>
internal sealed record SourceTiming(
    HealthStatus Status,
    IReadOnlyList<TimeSpan> LastRefreshPeriods,
    IReadOnlyList<ReadClass> LastReadClasses,
    TimeSpan? LastPassDuration,
    int? TagCount,
    IReadOnlyList<string> UnknownPaths,
    IReadOnlyList<string> BadLeaves,
    string? LastReadFailure,
    TimeSpan SinceLastRead
);

/// <summary>
/// Polls one PLC for every data source that shares it: each source (a <em>group</em>, keyed by its id) on its own
/// fixed-rate schedule, all sources that are due read together in one pass, one pass at a time.
/// </summary>
/// <remarks>
/// <para>
/// Owns the <see cref="IS7PlusPlc"/>, which allows one caller at a time: every access, the poll loop's and callers'
/// from outside (<see cref="WithPlcAsync"/>), goes through one gate.
/// </para>
/// <para>
/// A group is due at <c>NextDue</c>, which starts when the group is created. After a pass that read it, <c>NextDue</c>
/// moves on by the poll interval until it is past the pass's start: a group that fell due during a pass is read in the
/// next pass, right after, and at most once however many ticks it missed.
/// </para>
/// </remarks>
internal sealed class S7PlusPoller : IAsyncDisposable
{
    /// <summary>How often the PLC's program marker is compared, besides after each reconnect.</summary>
    internal static readonly TimeSpan ProgramMarkerPeriod = TimeSpan.FromSeconds(30);

    /// <summary>How old the CPU state read by the loop may be for <see cref="IsPlcRunningAsync"/> to answer with it.</summary>
    internal static readonly TimeSpan CpuStateMaxAge = ProgramMarkerPeriod * 2;

    /// <summary>Values older than this many max poll intervals make a source Unhealthy (older than one: Degraded).</summary>
    internal const int StaleUnhealthyFactor = 3;

    private const int ChannelCapacity = 10_000;

    private static readonly LeafValue Disconnected = LeafValue.Bad("disconnected");
    private static readonly LeafValue NotRead = LeafValue.Bad("not read");
    private static readonly IReadOnlyDictionary<string, LeafValue> NoValues = new Dictionary<string, LeafValue>();

    private readonly IS7PlusPlc _plc;
    private readonly TimeProvider _time;
    private readonly S7PlusMetrics _metrics;
    private readonly ILogger _logger;
    private readonly long _origin;

    /// <summary>Serializes every use of <see cref="_plc"/>.</summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Guards <see cref="_groups"/>, the groups' state, the wake-up and the broken/disposed state.</summary>
    private readonly Lock _sync = new();
    private readonly Dictionary<DataSourceId, Group> _groups = [];

    /// <summary>Subscribes in progress (resolving, or waiting for the PLC to be free); guarded by <see cref="_sync"/>.</summary>
    private readonly List<PendingSubscribe> _pending = [];
    private readonly CancellationTokenSource _stop = new();

    private Task? _loop;
    private CancellationTokenSource? _wakeWait;
    private bool _wakeRequested;
    private Exception? _brokenBy;
    private int _disposed;
    private volatile bool _connectionDown;

    /// <summary>The CPU state as last read, and when (monotonic); written under the gate, read by anyone.</summary>
    private volatile CpuState? _cpuState;

    // Used by StartAsync and then only by the loop, under the gate.
    private string? _programMarker;
    private TimeSpan _nextMarkerCheck;
    private bool _markerCheckDue;
    private long _seenConnects;

    public S7PlusPoller(IS7PlusPlc plc, TimeProvider time, S7PlusMetrics metrics, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(plc);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(metrics);
        ArgumentNullException.ThrowIfNull(logger);

        _plc = plc;
        _time = time;
        _metrics = metrics;
        _logger = logger;
        _origin = time.GetTimestamp();
    }

    /// <summary>
    /// Monotonic time since the poller was created: what schedules, refresh periods and ages are measured in, so a step
    /// of the wall clock (NTP, a manual change) neither stalls polling nor fakes late reads.
    /// </summary>
    private TimeSpan Now => _time.GetElapsedTime(_origin);

    /// <summary>The PLC's host, for logs and metrics.</summary>
    public string Host { get; init; } = "unknown";

    /// <summary>
    /// A non-transient failure (e.g. the login was rejected) ended polling: every subscription completed with it, and
    /// the pool retires this poller.
    /// </summary>
    public bool IsBroken
    {
        get
        {
            lock (_sync)
                return _brokenBy is not null;
        }
    }

    /// <summary>
    /// Whether the latest pass found the connection down; stays true until a pass reads successfully again, even if the
    /// driver reconnected meanwhile.
    /// </summary>
    public bool IsConnectionDown => _connectionDown;

    /// <summary>Raised after each read pass, once its updates are written. For tests.</summary>
    internal event Action? PassCompleted;

    /// <summary>Connects, reads the program marker and starts polling. Failures propagate.</summary>
    public async Task StartAsync(CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        if (_loop is not null)
        {
            throw new InvalidOperationException("The poller is already started.");
        }

        await _gate.WaitAsync(ct);

        try
        {
            long connecting = _time.GetTimestamp();

            try
            {
                await _plc.ConnectAsync(ct);
                _metrics.RecordConnect(Host, _time.GetElapsedTime(connecting), null);
            }
            catch (Exception exception)
            {
                _metrics.RecordConnect(Host, _time.GetElapsedTime(connecting), exception);
                throw;
            }

            _programMarker = await _plc.GetProgramMarkerAsync(ct);
            _cpuState = new CpuState(await _plc.IsRunningAsync(ct), Now);
            _nextMarkerCheck = Now + ProgramMarkerPeriod;
            _seenConnects = _plc.ConnectCount;
        }
        finally
        {
            _gate.Release();
        }

        _loop = Task.Run(() => LoopAsync(_stop.Token), CancellationToken.None);
    }

    /// <summary>
    /// Joins the group of <paramref name="source"/>'s id (created if missing, its settings and variables replaced by
    /// <paramref name="source"/>'s); reading the returned reader yields updates; disposing the subscription leaves the
    /// group. The variables are resolved now; the first pass that reads the group emits every one of them.
    /// </summary>
    public async Task<PollSubscription> SubscribeAsync(S7PlusDataSource source, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);

        S7PlusDataSourceConfiguration configuration = source.Configuration;
        DataSourceVariable[] variables = [.. source.S7PlusVariableEndpoints];
        Subscriber subscriber = new();

        // Until the group exists (resolving can wait for a busy PLC and take long), the health counts the wait.
        PendingSubscribe pending = new(source.Id, configuration.MaxPollInterval, Now);

        lock (_sync)
        {
            _pending.Add(pending);
        }

        Group group;

        try
        {
            group = await SubscribeUnderGateAsync();
        }
        finally
        {
            lock (_sync)
            {
                _pending.Remove(pending);
            }
        }

        if (group.UnknownPaths.Count > 0)
        {
            _logger.LogWarning(
                "PLC {Host} has no symbol for {Paths} of data source {SourceName}; they are Bad.",
                Host,
                group.UnknownPaths,
                source.Name
            );
        }

        Wake();

        return new PollSubscription(subscriber.Channel.Reader, () => Leave(group, subscriber));

        Task<Group> SubscribeUnderGateAsync() =>
            WithPlcAsync(
                async (plc, token) =>
                {
                    ResolvedVariable[] resolved = await ResolveAsync(plc, variables, token);

                    lock (_sync)
                    {
                        // Dispose and Break complete the subscribers they see under this lock, so none may join after.
                        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                        ThrowIfBroken();

                        if (!_groups.TryGetValue(source.Id, out Group? existing))
                        {
                            existing = new Group(source.Id, Now);
                            _groups.Add(source.Id, existing);
                        }

                        existing.Configure(
                            source.Name,
                            configuration.PollInterval,
                            configuration.MaxPollInterval,
                            variables,
                            resolved
                        );
                        existing.Subscribers.Add(subscriber);

                        return existing;
                    }
                },
                ct
            );
    }

    /// <summary>
    /// The read timing of the group of <paramref name="id"/>; while the source is only subscribing, the time it has
    /// waited for its first values; null if neither.
    /// </summary>
    /// <remarks>
    /// The status is the tracker's, at least Degraded while the source has unknown paths or bad tags, and Unhealthy
    /// while the connection is down (until the next successful pass). The age of the source's values counts too, so a
    /// read that never comes (a stuck pass, a busy PLC, a stalled loop) is not Healthy: older than the max poll interval
    /// is at least Degraded, older than <see cref="StaleUnhealthyFactor"/> times it is Unhealthy.
    /// </remarks>
    public SourceTiming? TimingOf(DataSourceId id)
    {
        ReadHealthTracker tracker;
        IReadOnlyList<string> unknownPaths;
        IReadOnlyList<string> badLeaves;
        string? failure;
        TimeSpan age;
        TimeSpan max;

        lock (_sync)
        {
            if (!_groups.TryGetValue(id, out Group? group))
            {
                PendingSubscribe? waiting = _pending.Where(pending => pending.Id == id).MinBy(pending => pending.Since);

                if (waiting is null)
                {
                    return null;
                }

                TimeSpan waited = Now - waiting.Since;

                return new SourceTiming(
                    Judge(HealthStatus.Healthy, waited, waiting.Max),
                    [],
                    [],
                    null,
                    null,
                    [],
                    [],
                    null,
                    waited
                );
            }

            tracker = group.Tracker;
            unknownPaths = group.UnknownPaths;
            badLeaves = group.BadLeaves;
            failure = group.LastReadFailure;
            age = Now - (group.LastFinished ?? group.Since);
            max = group.Max;
        }

        HealthStatus status = tracker.Status;

        if ((unknownPaths.Count > 0 || badLeaves.Count > 0) && status > HealthStatus.Degraded)
        {
            status = HealthStatus.Degraded;
        }

        return new SourceTiming(
            Judge(status, age, max),
            tracker.LastRefreshPeriods,
            tracker.LastReadClasses,
            tracker.LastPassDuration,
            tracker.LastTagCount,
            unknownPaths,
            badLeaves,
            failure,
            age
        );
    }

    /// <summary>
    /// <paramref name="status"/>, lowered by the age of the values (see <see cref="TimingOf"/>) and to Unhealthy while
    /// the connection is down.
    /// </summary>
    private HealthStatus Judge(HealthStatus status, TimeSpan age, TimeSpan max)
    {
        if (_connectionDown || age > max * StaleUnhealthyFactor)
        {
            return HealthStatus.Unhealthy;
        }

        return age > max && status > HealthStatus.Degraded ? HealthStatus.Degraded : status;
    }

    /// <summary>The groups other than <paramref name="changed"/>'s, for the poll budget check.</summary>
    public IReadOnlyList<PollBudgetParticipant> Participants(DataSourceId changed)
    {
        lock (_sync)
        {
            return
            [
                .. _groups
                    .Values.Where(group => group.Id != changed)
                    .Select(group => new PollBudgetParticipant(group.Name, group.Poll, group.Max, false)),
            ];
        }
    }

    /// <summary>The leaves the other groups than <paramref name="id"/>'s read.</summary>
    public IReadOnlySet<string> LeafPathsExcept(DataSourceId id)
    {
        lock (_sync)
        {
            return _groups
                .Values.Where(group => group.Id != id)
                .SelectMany(group => group.Variables)
                .SelectMany(variable => variable.Leaves)
                .ToHashSet(StringComparer.Ordinal);
        }
    }

    /// <summary>Whether the CPU is in RUN; waits for a pass in progress.</summary>
    /// <remarks>
    /// The loop reads the CPU state with every marker check (every <see cref="ProgramMarkerPeriod"/> and after a
    /// reconnect); while that is at most <see cref="CpuStateMaxAge"/> old it is the answer, so a long pass, a browse or a
    /// budget check holding the PLC does not delay it. Otherwise the PLC is asked once nothing else uses it, and
    /// <paramref name="timeout"/> starts only then: waiting for the PLC to be free is not the PLC failing to answer.
    /// </remarks>
    /// <exception cref="OperationCanceledException">The PLC did not answer within <paramref name="timeout"/>.</exception>
    public async Task<bool> IsPlcRunningAsync(TimeSpan timeout, CancellationToken ct)
    {
        if (_cpuState is { } cached && Now - cached.At <= CpuStateMaxAge)
        {
            return cached.Running;
        }

        return await WithPlcAsync(
            async (plc, token) =>
            {
                using CancellationTokenSource timer = new(timeout, _time);
                using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(
                    token,
                    timer.Token
                );
                bool running = await plc.IsRunningAsync(linked.Token);
                _cpuState = new CpuState(running, Now);

                return running;
            },
            ct
        );
    }

    /// <summary>
    /// Runs <paramref name="action"/> on the PLC once nothing else uses it (e.g. after the pass in progress).
    /// A non-transient failure breaks the poller and is thrown as <see cref="S7PlusConnectionLostException"/>.
    /// </summary>
    public async Task<T> WithPlcAsync<T>(Func<IS7PlusPlc, CancellationToken, Task<T>> action, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(action);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        await _gate.WaitAsync(ct);

        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

            return await action(_plc, ct);
        }
        catch (S7PlusConnectionLostException exception)
        {
            Break(exception);
            throw;
        }
        catch (S7CommPlusException exception) when (!exception.IsTransient)
        {
            S7PlusConnectionLostException lost = ConnectionLost(exception);
            Break(lost);
            throw lost;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Stops polling, completes every subscription and disposes the PLC.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _stop.CancelAsync();

        if (_loop is { } loop)
        {
            await loop.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        foreach (Subscriber subscriber in AllSubscribers())
        {
            subscriber.Channel.Writer.TryComplete();
        }

        // After a call from outside that may still be running.
        await _gate.WaitAsync(CancellationToken.None);

        try
        {
            await _plc.DisposeAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task LoopAsync(CancellationToken stop)
    {
        try
        {
            while (true)
            {
                await WaitUntilDueAsync(stop);

                if (await RunPassAsync(stop))
                {
                    PassCompleted?.Invoke();
                }
            }
        }
        catch (Exception) when (stop.IsCancellationRequested)
        {
            // Disposed or broken. Whatever a call in progress threw then is its cancellation: the driver wraps a
            // cancelled wait in a transient S7CommPlusException, e.g. during a marker check or a re-resolve.
        }
        catch (S7PlusConnectionLostException exception)
        {
            Break(exception);
        }
        catch (Exception exception)
        {
            // A bug or an unexpected driver failure: end the streams so the routes reconnect, rather than stop silently.
            _logger.LogError(exception, "Polling PLC {Host} failed.", Host);
            Break(exception);
        }
    }

    /// <summary>Waits until the earliest group is due, or until woken because a group was added.</summary>
    private async Task WaitUntilDueAsync(CancellationToken stop)
    {
        CancellationTokenSource wait;
        TimeSpan delay;
        TimeSpan? next = null;

        lock (_sync)
        {
            if (_wakeRequested)
            {
                _wakeRequested = false;
                return;
            }

            foreach (Group group in _groups.Values)
            {
                if (next is null || group.NextDue < next)
                {
                    next = group.NextDue;
                }
            }

            TimeSpan now = Now;

            if (next <= now)
            {
                return;
            }

            delay = next is { } due ? due - now : Timeout.InfiniteTimeSpan;
            wait = _wakeWait = CancellationTokenSource.CreateLinkedTokenSource(stop);
        }

        try
        {
            Task delayed = Task.Delay(delay, _time, wait.Token);

            // The timer runs from when it was created: if the clock moved past the due time since 'now' was read, the
            // timer would fire a whole delay too late.
            if (next is { } dueTime && Now >= dueTime)
            {
                await wait.CancelAsync();
            }

            // ForceYielding: the loop goes on on the thread pool, not inline on the thread that woke it (a subscriber,
            // or the fake time provider in tests).
            await delayed.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ForceYielding);
        }
        finally
        {
            lock (_sync)
            {
                _wakeWait = null;
            }

            wait.Dispose();
        }

        stop.ThrowIfCancellationRequested();
    }

    private void Wake()
    {
        CancellationTokenSource? wait;

        lock (_sync)
        {
            _wakeRequested = true;
            wait = _wakeWait;
        }

        try
        {
            wait?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The wait just ended; the loop sees _wakeRequested before it waits again.
        }
    }

    /// <summary>Reads the groups that are due, if any, and writes their updates. False if none was due.</summary>
    private async Task<bool> RunPassAsync(CancellationToken stop)
    {
        PassGroup[] due;
        TimeSpan started;
        TimeSpan finished;
        DateTimeOffset startedAt;
        DateTimeOffset finishedAt;
        IReadOnlyDictionary<string, LeafValue> values = NoValues;
        bool down;
        int tagCount;

        await _gate.WaitAsync(stop);

        try
        {
            ObserveReconnects();
            await CheckProgramMarkerAsync(stop);

            started = Now;
            startedAt = _time.GetUtcNow();

            lock (_sync)
            {
                due =
                [
                    .. _groups
                        .Values.Where(group => group.NextDue <= started)
                        .Select(group => new PassGroup(group, group.Variables)),
                ];
            }

            if (due.Length == 0)
            {
                return false;
            }

            string[] paths =
            [
                .. due.SelectMany(group => group.Variables)
                    .SelectMany(variable => variable.Leaves)
                    .Distinct(StringComparer.Ordinal),
            ];
            tagCount = paths.Length;

            try
            {
                if (paths.Length > 0)
                {
                    values = await _plc.ReadAsync(paths, stop);
                }

                down = !_plc.IsConnected;
            }
            catch (S7CommPlusException exception) when (!exception.IsTransient)
            {
                throw ConnectionLost(exception);
            }
            catch (S7CommPlusException exception) when (!stop.IsCancellationRequested)
            {
                _logger.LogWarning(exception, "Reading PLC {Host} failed; treating the connection as down.", Host);
                down = true;
            }

            finished = Now;
            finishedAt = _time.GetUtcNow();
        }
        finally
        {
            _gate.Release();
        }

        TimeSpan passDuration = finished - started;
        List<(PassGroup Group, Subscriber[] Subscribers)> targets = [];

        lock (_sync)
        {
            foreach (Group group in _groups.Values)
            {
                if (down)
                {
                    // The outage is reported as Unhealthy; the first read after it starts a new refresh period.
                    group.LastFinished = null;
                }
                else if (_connectionDown)
                {
                    // Back: the values' age counts from now until each group's first read.
                    group.Since = finished;
                }
            }

            foreach (PassGroup pass in due)
            {
                Group group = pass.Group;

                if (!IsCurrent(group))
                {
                    continue; // Its last subscriber left during the pass.
                }

                while (group.NextDue <= started)
                {
                    group.NextDue += group.Poll;
                }

                if (!down)
                {
                    RecordRead(group, pass.Variables, values, finished, passDuration, tagCount);
                }

                targets.Add((pass, [.. group.Subscribers]));
            }

            if (down)
            {
                // Every subscriber learns of the outage now, not only those of the groups that were due.
                foreach (Group group in _groups.Values.Where(group => due.All(pass => pass.Group != group)))
                {
                    targets.Add((new PassGroup(group, group.Variables), [.. group.Subscribers]));
                }
            }
        }

        if (down != _connectionDown)
        {
            if (down)
            {
                _logger.LogWarning("The connection to PLC {Host} is down; its values are Bad until it is back.", Host);
            }
            else
            {
                _logger.LogInformation("The connection to PLC {Host} is back.", Host);
            }

            _connectionDown = down;
        }

        if (!down)
        {
            _metrics.RecordPass(Host, passDuration, tagCount);
        }

        foreach ((PassGroup pass, Subscriber[] subscribers) in targets)
        {
            Emit(pass.Group.Id.ToString(), pass.Variables, subscribers, values, down, startedAt, finishedAt);
        }

        return true;
    }

    /// <summary>
    /// Judges the group's read from its leaves' outcomes. A read in which any leaf timed out or failed did not deliver
    /// the values: it counts as late, and the group's last completed read stays the previous one. Otherwise the refresh
    /// period is recorded, unless this is the group's first read. Leaves the PLC reports bad are kept for the health.
    /// </summary>
    private void RecordRead(
        Group group,
        ResolvedVariable[] variables,
        IReadOnlyDictionary<string, LeafValue> values,
        TimeSpan finished,
        TimeSpan passDuration,
        int tagCount
    )
    {
        string? failure = null;
        List<string> badLeaves = [];

        foreach (string leaf in variables.SelectMany(variable => variable.Leaves).Distinct(StringComparer.Ordinal))
        {
            LeafValue value = values.GetValueOrDefault(leaf) ?? NotRead;

            if (value.IsSuccess)
            {
                continue;
            }

            if (value.IsReadFailure)
            {
                // A timeout names the problem best when chunks failed in different ways.
                failure = failure is null || value.Status == "timeout" ? value.Status : failure;
            }
            else
            {
                badLeaves.Add($"{leaf} ({value.Status})");
            }
        }

        group.BadLeaves = badLeaves;
        group.LastReadFailure = failure;
        string sourceId = group.Id.ToString();

        if (failure is not null)
        {
            TimeSpan sinceRead = finished - (group.LastFinished ?? group.Since);

            group.Tracker.Record(sinceRead, passDuration, tagCount, failed: true);
            _metrics.RecordRefresh(sourceId, sinceRead, ReadClass.Late);
            _metrics.RecordLateRead(sourceId);

            return;
        }

        if (group.LastFinished is { } previous)
        {
            TimeSpan refresh = finished - previous;
            ReadClass readClass = ReadHealthTracker.Classify(refresh, group.Poll, group.Max);

            group.Tracker.Record(refresh, passDuration, tagCount);
            _metrics.RecordRefresh(sourceId, refresh, readClass);

            if (readClass == ReadClass.Late)
            {
                _metrics.RecordLateRead(sourceId);
            }
        }

        group.LastFinished = finished;
    }

    /// <summary>
    /// Writes an update of every variable whose leaves or quality changed for the subscriber, and counts each update
    /// once as received, however many subscribers get it.
    /// </summary>
    private void Emit(
        string sourceId,
        ResolvedVariable[] variables,
        Subscriber[] subscribers,
        IReadOnlyDictionary<string, LeafValue> values,
        bool down,
        DateTimeOffset started,
        DateTimeOffset finished
    )
    {
        if (subscribers.Length == 0)
        {
            return;
        }

        int good = 0;
        int bad = 0;

        foreach (ResolvedVariable variable in variables)
        {
            LeafValue[] leaves;
            DataQuality quality;

            if (variable.Node is null)
            {
                leaves = [];
                quality = DataQuality.Bad;
            }
            else if (down)
            {
                leaves = [.. variable.Leaves.Select(_ => Disconnected)];
                quality = DataQuality.Bad;
            }
            else
            {
                leaves = [.. variable.Leaves.Select(path => values.GetValueOrDefault(path) ?? NotRead)];
                quality = leaves.All(leaf => leaf.IsSuccess) ? DataQuality.Good : DataQuality.Bad;
            }

            VariableUpdate? update = null;

            foreach (Subscriber subscriber in subscribers)
            {
                if (!subscriber.Changed(variable.Variable.Path, leaves, quality))
                {
                    continue;
                }

                if (update is null)
                {
                    object? value =
                        variable.Node is null || down ? null : S7PlusStructureValue.Build(variable.Node, values).Value;
                    update = new VariableUpdate(variable.Variable, value, quality, started, finished);
                }

                // Never fails while the channel is open (DropOldest); a completed one has left.
                subscriber.Channel.Writer.TryWrite(update);
            }

            if (update is null)
            {
                continue;
            }

            if (quality == DataQuality.Good)
            {
                good++;
            }
            else
            {
                bad++;
            }
        }

        _metrics.RecordReceived(sourceId, DataQuality.Good, good);
        _metrics.RecordReceived(sourceId, DataQuality.Bad, bad);
    }

    /// <summary>
    /// A reconnect since the last look (the PLC's connect count went up, however briefly the connection was down)
    /// calls for a marker check.
    /// </summary>
    private void ObserveReconnects()
    {
        long connects = _plc.ConnectCount;

        if (connects != _seenConnects)
        {
            _seenConnects = connects;
            _markerCheckDue = true;
        }
    }

    /// <summary>
    /// If due (periodically, or after a reconnect), reads the CPU state for the health check and compares the program
    /// marker; when the program changed, drops the resolved symbols, resolves every group again and makes every
    /// variable emit again. Runs under the gate.
    /// </summary>
    private async Task CheckProgramMarkerAsync(CancellationToken stop)
    {
        TimeSpan now = Now;

        if ((!_markerCheckDue && now < _nextMarkerCheck) || !_plc.IsConnected)
        {
            return;
        }

        _markerCheckDue = false;
        _nextMarkerCheck = now + ProgramMarkerPeriod;

        try
        {
            _cpuState = new CpuState(await _plc.IsRunningAsync(stop), Now);

            string marker = await _plc.GetProgramMarkerAsync(stop);

            if (marker == _programMarker)
            {
                return;
            }

            _logger.LogInformation("The program of PLC {Host} changed; resolving its variables again.", Host);
            await _plc.InvalidateSymbolsAsync(stop);

            Group[] groups;

            lock (_sync)
            {
                groups = [.. _groups.Values];
            }

            foreach (Group group in groups)
            {
                DataSourceVariable[] sources;

                lock (_sync)
                {
                    sources = group.Sources;
                }

                ResolvedVariable[] resolved = await ResolveAsync(_plc, sources, stop);

                lock (_sync)
                {
                    group.SetVariables(resolved);

                    foreach (Subscriber subscriber in group.Subscribers)
                    {
                        subscriber.Forget();
                    }
                }
            }

            // Only now: a check that failed half way is repeated in full.
            _programMarker = marker;
        }
        catch (S7CommPlusException exception) when (!exception.IsTransient)
        {
            throw ConnectionLost(exception);
        }
        catch (S7CommPlusException exception) when (!stop.IsCancellationRequested)
        {
            // Not again with the next pass (every 100 ms at most): that would load the PLC and flood the log. The next
            // check is a period away, or sooner after a reconnect; the marker is only stored once a check succeeded.
            _logger.LogWarning(
                exception,
                "Checking the program of PLC {Host} failed; trying again in {Seconds} s.",
                Host,
                ProgramMarkerPeriod.TotalSeconds
            );
        }
    }

    private static async Task<ResolvedVariable[]> ResolveAsync(
        IS7PlusPlc plc,
        IReadOnlyList<DataSourceVariable> variables,
        CancellationToken ct
    )
    {
        ResolvedVariable[] resolved = new ResolvedVariable[variables.Count];

        for (int i = 0; i < variables.Count; i++)
        {
            S7PlusNode? node = await plc.ResolveAsync(variables[i].Path, ct);
            resolved[i] = new ResolvedVariable(variables[i], node, node is null ? [] : [.. node.LeafPaths()]);
        }

        string[] leaves = [.. resolved.SelectMany(variable => variable.Leaves).Distinct(StringComparer.Ordinal)];

        // Now, not on each read. A leaf the PLC has no tag for reads as Bad("unknown symbol"), which the health names.
        if (leaves.Length > 0)
        {
            await plc.ResolveTagsAsync(leaves, ct);
        }

        return resolved;
    }

    private void Leave(Group group, Subscriber subscriber)
    {
        lock (_sync)
        {
            group.Subscribers.Remove(subscriber);

            if (group.Subscribers.Count == 0 && IsCurrent(group))
            {
                _groups.Remove(group.Id);
            }
        }

        subscriber.Channel.Writer.TryComplete();
    }

    /// <summary>Ends polling for good: completes every subscription with <paramref name="failure"/>.</summary>
    private void Break(Exception failure)
    {
        Subscriber[] subscribers;

        lock (_sync)
        {
            if (_brokenBy is not null)
            {
                return;
            }

            _brokenBy = failure;
            subscribers = [.. _groups.Values.SelectMany(group => group.Subscribers)];
        }

        _logger.LogError(failure, "Polling PLC {Host} stopped; its subscriptions end.", Host);

        foreach (Subscriber subscriber in subscribers)
        {
            subscriber.Channel.Writer.TryComplete(failure);
        }

        _stop.Cancel();
    }

    private void ThrowIfBroken()
    {
        if (_brokenBy is { } failure)
        {
            throw new S7PlusConnectionLostException(
                $"Polling PLC {Host} stopped: {failure.Message}",
                failure.InnerException ?? failure
            );
        }
    }

    private Subscriber[] AllSubscribers()
    {
        lock (_sync)
        {
            return [.. _groups.Values.SelectMany(group => group.Subscribers)];
        }
    }

    /// <summary>Whether <paramref name="group"/> is still the group of its id. Call under <see cref="_sync"/>.</summary>
    private bool IsCurrent(Group group) =>
        _groups.TryGetValue(group.Id, out Group? current) && ReferenceEquals(current, group);

    private S7PlusConnectionLostException ConnectionLost(S7CommPlusException exception) =>
        new($"S7 PLC {Host} connection failed and cannot recover by itself: {exception.Message}", exception);

    /// <summary>A variable resolved to its tree; <see cref="Node"/> is null if the PLC has no such symbol.</summary>
    private sealed record ResolvedVariable(DataSourceVariable Variable, S7PlusNode? Node, string[] Leaves);

    /// <summary>A subscribe of the source <see cref="Id"/> that started at <see cref="Since"/> and has no group yet.</summary>
    private sealed record PendingSubscribe(DataSourceId Id, TimeSpan Max, TimeSpan Since);

    /// <summary>Whether the CPU was in RUN, and when that was read (monotonic).</summary>
    private sealed record CpuState(bool Running, TimeSpan At);

    /// <summary>A group as a pass read it: its variables at the start of the pass.</summary>
    private sealed record PassGroup(Group Group, ResolvedVariable[] Variables);

    /// <summary>The subscribers of one data source, its schedule and its read timing. Guarded by <see cref="_sync"/>.</summary>
    private sealed class Group(DataSourceId id, TimeSpan nextDue)
    {
        public DataSourceId Id { get; } = id;

        public string Name { get; private set; } = string.Empty;

        public TimeSpan Poll { get; private set; }

        public TimeSpan Max { get; private set; }

        public ReadHealthTracker Tracker { get; private set; } = null!;

        /// <summary>The source's variables, kept to resolve them again after a program change.</summary>
        public DataSourceVariable[] Sources { get; private set; } = [];

        public ResolvedVariable[] Variables { get; private set; } = [];

        public IReadOnlyList<string> UnknownPaths { get; private set; } = [];

        /// <summary>
        /// What the age of the values counts from while the group has no completed read: its creation, or when the
        /// connection came back.
        /// </summary>
        public TimeSpan Since { get; set; } = nextDue;

        public TimeSpan NextDue { get; set; } = nextDue;

        /// <summary>When the group's previous completed read finished; null before its first one.</summary>
        public TimeSpan? LastFinished { get; set; }

        /// <summary>Leaves the PLC reported bad in the latest read, with the reason.</summary>
        public IReadOnlyList<string> BadLeaves { get; set; } = [];

        /// <summary>Why the latest read failed (timeout, error), or null.</summary>
        public string? LastReadFailure { get; set; }

        public List<Subscriber> Subscribers { get; } = [];

        public void Configure(
            string name,
            TimeSpan poll,
            TimeSpan max,
            DataSourceVariable[] sources,
            ResolvedVariable[] resolved
        )
        {
            if (Tracker is null || poll != Poll || max != Max)
            {
                Tracker = new ReadHealthTracker(poll, max);
            }

            Name = name;
            Poll = poll;
            Max = max;
            Sources = sources;
            SetVariables(resolved);
        }

        public void SetVariables(ResolvedVariable[] resolved)
        {
            Variables = resolved;
            UnknownPaths =
            [
                .. resolved.Where(variable => variable.Node is null).Select(variable => variable.Variable.Path),
            ];
        }
    }

    /// <summary>One subscription's channel and what it was last sent, per variable path.</summary>
    private sealed class Subscriber
    {
        /// <summary>Only the loop uses it (writes, and clears it after a program change), so it needs no lock.</summary>
        private readonly Dictionary<string, (LeafValue[] Leaves, DataQuality Quality)> _sent = new(
            StringComparer.Ordinal
        );

        public Channel<VariableUpdate> Channel { get; } =
            System.Threading.Channels.Channel.CreateBounded<VariableUpdate>(
                new BoundedChannelOptions(ChannelCapacity) { FullMode = BoundedChannelFullMode.DropOldest }
            );

        /// <summary>Whether the variable changed since it was last sent; if so, remembers it as sent.</summary>
        public bool Changed(string path, LeafValue[] leaves, DataQuality quality)
        {
            if (
                _sent.TryGetValue(path, out (LeafValue[] Leaves, DataQuality Quality) sent)
                && sent.Quality == quality
                && sent.Leaves.Length == leaves.Length
                && sent.Leaves.Zip(leaves).All(pair => LeafValue.AreEqual(pair.First, pair.Second))
            )
            {
                return false;
            }

            _sent[path] = (leaves, quality);

            return true;
        }

        /// <summary>Makes every variable count as changed at the next pass.</summary>
        public void Forget() => _sent.Clear();
    }
}

/// <summary>A subscription to a poller's group: its updates, until disposed.</summary>
internal sealed class PollSubscription : IAsyncDisposable
{
    private readonly Action _leave;
    private int _disposed;

    internal PollSubscription(ChannelReader<VariableUpdate> updates, Action leave)
    {
        Updates = updates;
        _leave = leave;
    }

    /// <summary>
    /// The updates; completes when the subscription is disposed or the poller disposed, and with the failure when the
    /// poller broke (<see cref="S7PlusConnectionLostException"/>).
    /// </summary>
    public ChannelReader<VariableUpdate> Updates { get; }

    /// <summary>Leaves the group; its leaves are no longer read once no subscriber is left.</summary>
    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _leave();
        }

        return ValueTask.CompletedTask;
    }
}
