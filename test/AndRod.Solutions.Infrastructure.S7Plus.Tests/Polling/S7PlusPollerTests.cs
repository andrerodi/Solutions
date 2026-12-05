using AndRod.Solutions.Base.Domain.ValueObjects;
using AndRod.Solutions.Domain.DataPoints;
using AndRod.Solutions.Domain.DataSources.S7Plus;
using AndRod.Solutions.Infrastructure.S7Plus.Health;
using AndRod.Solutions.Infrastructure.S7Plus.Plc;
using AndRod.Solutions.Infrastructure.S7Plus.Polling;
using AndRod.Solutions.Infrastructure.S7Plus.Values;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using S7CommPlusDriver;

namespace AndRod.Solutions.Infrastructure.S7Plus.Tests.Polling;

/// <summary>
/// The poller against an in-memory PLC in fake time. The tests never sleep: they advance the fake time and wait for
/// the poller's <c>PassCompleted</c> signal (with a timeout only as a safety net).
/// </summary>
public sealed class S7PlusPollerTests : IAsyncLifetime
{
    private static readonly TimeSpan SafetyTimeout = TimeSpan.FromSeconds(10);
    private static readonly DateTimeOffset Start = new(2026, 11, 24, 8, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _time = new(Start);
    private readonly FakeS7PlusPlc _plc;
    private readonly ServiceProvider _services = new ServiceCollection().AddMetrics().BuildServiceProvider();
    private readonly S7PlusPoller _poller;
    private readonly SemaphoreSlim _passes = new(0);
    private readonly RecordingLogger _log = new();

    public S7PlusPollerTests()
    {
        _plc = new FakeS7PlusPlc(_time);
        _poller = new S7PlusPoller(
            _plc,
            _time,
            new S7PlusMetrics(_services.GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>()),
            _log
        );
        _poller.PassCompleted += () => _passes.Release();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await _poller.DisposeAsync();
        await _services.DisposeAsync();

        Assert.True(_plc.MaxConcurrentCalls <= 1, $"{_plc.MaxConcurrentCalls} callers used the PLC at the same time.");
    }

    [Fact]
    public async Task Subscribe_FirstPass_EmitsEveryVariable()
    {
        _plc.AddLeaf("DB.A", 1);
        _plc.AddLeaf("DB.B", true);
        _plc.AddStructure("DB.S", ("x", 3), ("y", 4.5f));
        await _poller.StartAsync(Ct);

        await using PollSubscription subscription = await _poller.SubscribeAsync(
            Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A", "DB.B", "DB.S"),
            Ct
        );
        await PassAsync();

        List<VariableUpdate> updates = Drain(subscription);
        Assert.Equal(["DB.A", "DB.B", "DB.S"], updates.Select(u => u.Variable.Path));
        Assert.All(updates, u => Assert.Equal(DataQuality.Good, u.Quality));
        Assert.All(updates, u => Assert.Equal(Start, u.PassStarted));
        Assert.All(updates, u => Assert.Equal(Start, u.PassFinished));
        Assert.Equal(1, updates[0].Value);
        Assert.Equal(true, updates[1].Value);
        Dictionary<string, object?> structure = Assert.IsType<Dictionary<string, object?>>(updates[2].Value);
        Assert.Equal(3, structure["x"]);
        Assert.Equal(4.5f, structure["y"]);
        Assert.Single(_plc.Reads);
    }

    [Fact]
    public async Task Tags_ResolvedWhenSubscribing_NotOnEachRead()
    {
        _plc.AddLeaf("DB.A", 1);
        _plc.AddStructure("DB.S", ("x", 3));
        await _poller.StartAsync(Ct);
        S7PlusDataSource source = Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A", "DB.S");

        await using PollSubscription subscription = await _poller.SubscribeAsync(source, Ct);

        Assert.Equal(1, _plc.TagResolveCount);
        Assert.Equal(["DB.A", "DB.S.x"], _plc.ResolvedTags.Keys.Order(StringComparer.Ordinal));
        await PassAsync();
        await AdvanceToPassAsync(TimeSpan.FromSeconds(1));
        await AdvanceToPassAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(1, _plc.TagResolveCount);
        Assert.All(Drain(subscription), u => Assert.Equal(DataQuality.Good, u.Quality));
        Assert.Equal(HealthStatus.Healthy, _poller.TimingOf(source.Id)!.Status);
    }

    [Fact]
    public async Task Tags_TransientResolveFailure_FailsTheSubscribe()
    {
        _plc.AddLeaf("DB.A", 1);
        await _poller.StartAsync(Ct);
        S7CommPlusConnectionException failure = new("GetTags", "x", 1, true, "timed out");
        _plc.TagResolveFailure = failure;
        S7PlusDataSource source = Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A");

        Assert.Same(
            failure,
            await Assert.ThrowsAsync<S7CommPlusConnectionException>(() => _poller.SubscribeAsync(source, Ct))
        );

        Assert.False(_poller.IsBroken);
        Assert.Null(_poller.TimingOf(source.Id));
        await using PollSubscription subscription = await _poller.SubscribeAsync(source, Ct);
        await PassAsync();
        Assert.Equal(DataQuality.Good, Assert.Single(Drain(subscription)).Quality);
    }

    [Fact]
    public async Task UnchangedValues_EmitNothing()
    {
        _plc.AddLeaf("DB.A", 1);
        _plc.AddStructure("DB.S", ("x", 3));
        await _poller.StartAsync(Ct);
        await using PollSubscription subscription = await _poller.SubscribeAsync(
            Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A", "DB.S"),
            Ct
        );
        await PassAsync();
        Drain(subscription);

        await AdvanceToPassAsync(TimeSpan.FromSeconds(1));
        await AdvanceToPassAsync(TimeSpan.FromSeconds(1));

        Assert.Empty(Drain(subscription));
        Assert.Equal(3, _plc.Reads.Count);
    }

    [Fact]
    public async Task Received_CountsOnlyTheVariablesThatChanged()
    {
        using MetricCollector<long> received = new(
            _services.GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>(),
            S7PlusMetrics.METER_NAME,
            "androd.s7plus.datapoints.received"
        );
        _plc.AddLeaf("DB.A", 1);
        _plc.AddLeaf("DB.B", 2);
        await _poller.StartAsync(Ct);
        S7PlusDataSource source = Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A", "DB.B");
        await using PollSubscription subscription = await _poller.SubscribeAsync(source, Ct);

        await PassAsync();
        await AdvanceToPassAsync(TimeSpan.FromSeconds(1));
        _plc.Values["DB.A"] = LeafValue.Ok(10);
        await AdvanceToPassAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(3, Drain(subscription).Count);
        IReadOnlyList<CollectedMeasurement<long>> measurements = received.GetMeasurementSnapshot();
        Assert.Equal(3, measurements.Sum(m => m.Value));
        Assert.All(measurements, m => Assert.Equal(source.Id.ToString(), m.Tags[S7PlusMetrics.TAG_SOURCE_ID]));
        Assert.All(measurements, m => Assert.Equal("good", m.Tags[S7PlusMetrics.TAG_QUALITY]));
    }

    [Fact]
    public async Task OneLeafOfStructureChanges_EmitsWholeStructureOnce()
    {
        _plc.AddLeaf("DB.A", 1);
        _plc.AddStructure("DB.S", ("x", 3), ("y", 4));
        await _poller.StartAsync(Ct);
        await using PollSubscription subscription = await _poller.SubscribeAsync(
            Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A", "DB.S"),
            Ct
        );
        await PassAsync();
        Drain(subscription);

        _plc.Values["DB.S.x"] = LeafValue.Ok(30);
        await AdvanceToPassAsync(TimeSpan.FromSeconds(1));

        VariableUpdate update = Assert.Single(Drain(subscription));
        Assert.Equal("DB.S", update.Variable.Path);
        Assert.Equal(DataQuality.Good, update.Quality);
        Assert.Equal(Start + TimeSpan.FromSeconds(1), update.PassStarted);
        Dictionary<string, object?> structure = Assert.IsType<Dictionary<string, object?>>(update.Value);
        Assert.Equal(30, structure["x"]);
        Assert.Equal(4, structure["y"]);
    }

    [Fact]
    public async Task TwoSources_ReadAtOwnIntervals()
    {
        _plc.AddLeaf("DB.Fast", 1);
        _plc.AddLeaf("DB.Slow", 2);
        _plc.AddLeaf("DB.Shared", 3);
        await _poller.StartAsync(Ct);
        await using PollSubscription fast = await _poller.SubscribeAsync(
            Source("Fast", TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(1), "DB.Fast", "DB.Shared"),
            Ct
        );
        await PassAsync();
        await using PollSubscription slow = await _poller.SubscribeAsync(
            Source("Slow", TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(120), "DB.Slow", "DB.Shared"),
            Ct
        );
        await PassAsync();

        // Up to 60.5 s: the fast source is due every 500 ms, the slow one again at 60 s.
        for (int i = 0; i < 121; i++)
        {
            await AdvanceToPassAsync(TimeSpan.FromMilliseconds(500));
        }

        Assert.Equal(122, _plc.LeafReads("DB.Fast"));
        Assert.Equal(2, _plc.LeafReads("DB.Slow"));
        string[] bothDue = _plc.Reads.Where(read => read.Contains("DB.Slow")).Last();
        Assert.Equal(["DB.Fast", "DB.Shared", "DB.Slow"], bothDue.Order(StringComparer.Ordinal));
        Assert.All(_plc.Reads, read => Assert.Equal(read.Length, read.Distinct().Count()));
    }

    [Fact]
    public async Task TwoSubscribers_SameSource_ReadOncePerTick_BothGetInitialValues()
    {
        _plc.AddLeaf("DB.A", 1);
        _plc.AddLeaf("DB.B", 2);
        await _poller.StartAsync(Ct);
        S7PlusDataSource source = Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A", "DB.B");
        await using PollSubscription first = await _poller.SubscribeAsync(source, Ct);
        await PassAsync();
        Assert.Equal(2, Drain(first).Count);

        await using PollSubscription second = await _poller.SubscribeAsync(source, Ct);
        await AdvanceToPassAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(["DB.A", "DB.B"], Drain(second).Select(u => u.Variable.Path));
        Assert.Empty(Drain(first));
        Assert.Equal(2, _plc.Reads.Count);
        Assert.All(_plc.Reads, read => Assert.Equal(["DB.A", "DB.B"], read.Order(StringComparer.Ordinal)));
    }

    [Fact]
    public async Task SlowPass_SkipsMissedTicksNoBurst()
    {
        _plc.AddLeaf("DB.A", 1);
        _plc.ReadDuration = TimeSpan.FromMilliseconds(1_300);
        await _poller.StartAsync(Ct);
        S7PlusDataSource source = Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), "DB.A");
        await using PollSubscription subscription = await _poller.SubscribeAsync(source, Ct);

        for (int i = 0; i < 4; i++)
        {
            await ReadStartAsync();
            _time.Advance(_plc.ReadDuration);
            await PassAsync();
        }

        // One read per pass however late, each pass starting right after the previous one.
        Assert.Equal(4, _plc.Reads.Count);
        Assert.All(_plc.Reads, read => Assert.Equal(["DB.A"], read));
        SourceTiming timing = Assert.IsType<SourceTiming>(_poller.TimingOf(source.Id));
        Assert.Equal(Enumerable.Repeat(TimeSpan.FromMilliseconds(1_300), 3), timing.LastRefreshPeriods);
        Assert.Equal(TimeSpan.FromMilliseconds(1_300), timing.LastPassDuration);
    }

    [Fact]
    public async Task Subscribe_UnknownPath_EmitsBadAndKeepsOthers()
    {
        _plc.AddLeaf("DB.A", 1);
        await _poller.StartAsync(Ct);
        S7PlusDataSource source = Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A", "DB.Gone");
        await using PollSubscription subscription = await _poller.SubscribeAsync(source, Ct);
        await PassAsync();

        List<VariableUpdate> updates = Drain(subscription);
        Assert.Equal(["DB.A", "DB.Gone"], updates.Select(u => u.Variable.Path));
        Assert.Equal((1, DataQuality.Good), (updates[0].Value, updates[0].Quality));
        Assert.Equal((null, DataQuality.Bad), (updates[1].Value, updates[1].Quality));
        Assert.All(_plc.Reads, read => Assert.DoesNotContain("DB.Gone", read));

        SourceTiming timing = Assert.IsType<SourceTiming>(_poller.TimingOf(source.Id));
        Assert.Equal(["DB.Gone"], timing.UnknownPaths);
        Assert.Equal(HealthStatus.Degraded, timing.Status);

        await AdvanceToPassAsync(TimeSpan.FromSeconds(1));
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public async Task Pass_WithTimedOutLeaves_EmitsBadThenRecovers()
    {
        _plc.AddLeaf("DB.A", 1);
        _plc.AddLeaf("DB.B", 2);
        await _poller.StartAsync(Ct);
        S7PlusDataSource source = Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A", "DB.B");
        await using PollSubscription subscription = await _poller.SubscribeAsync(source, Ct);
        await PassAsync();
        Drain(subscription);

        _plc.Values["DB.A"] = LeafValue.Bad("timeout");
        await AdvanceToPassAsync(TimeSpan.FromSeconds(1));

        VariableUpdate bad = Assert.Single(Drain(subscription));
        Assert.Equal(("DB.A", null, DataQuality.Bad), (bad.Variable.Path, bad.Value, bad.Quality));
        Assert.False(_poller.IsBroken);
        Assert.False(_poller.IsConnectionDown);
        SourceTiming timing = _poller.TimingOf(source.Id)!;
        Assert.Equal(HealthStatus.Degraded, timing.Status);
        Assert.Equal(ReadClass.Late, timing.LastReadClasses[^1]);
        Assert.Equal("timeout", timing.LastReadFailure);

        _plc.Values["DB.A"] = LeafValue.Ok(1);
        await AdvanceToPassAsync(TimeSpan.FromSeconds(1));

        VariableUpdate good = Assert.Single(Drain(subscription));
        Assert.Equal(("DB.A", (object?)1, DataQuality.Good), (good.Variable.Path, good.Value, good.Quality));
        Assert.Null(_poller.TimingOf(source.Id)!.LastReadFailure);
    }

    [Fact]
    public async Task Pass_TimesOutThreeTimes_UnhealthyButOtherValuesKeepComing()
    {
        _plc.AddLeaf("DB.A", 1);
        _plc.AddLeaf("DB.B", 2);
        await _poller.StartAsync(Ct);
        S7PlusDataSource source = Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A", "DB.B");
        await using PollSubscription subscription = await _poller.SubscribeAsync(source, Ct);
        await PassAsync();
        Drain(subscription);

        _plc.Values["DB.A"] = LeafValue.Bad("timeout");

        for (int i = 0; i < 3; i++)
        {
            _plc.Values["DB.B"] = LeafValue.Ok(10 + i);
            await AdvanceToPassAsync(TimeSpan.FromSeconds(1));
            Assert.Contains(Drain(subscription), u => u.Variable.Path == "DB.B" && Equals(u.Value, 10 + i));
        }

        SourceTiming timing = _poller.TimingOf(source.Id)!;
        Assert.Equal(HealthStatus.Unhealthy, timing.Status);
        Assert.Equal([ReadClass.Late, ReadClass.Late, ReadClass.Late], timing.LastReadClasses);
        Assert.False(_poller.IsConnectionDown);
    }

    [Fact]
    public async Task Pass_TransientReadError_IsLateNotConnectionDown()
    {
        _plc.AddLeaf("DB.A", 1);
        await _poller.StartAsync(Ct);
        S7PlusDataSource source = Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A");
        await using PollSubscription subscription = await _poller.SubscribeAsync(source, Ct);
        await PassAsync();
        Drain(subscription);

        _plc.Values["DB.A"] = LeafValue.Bad("error: socket reset");
        await AdvanceToPassAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(DataQuality.Bad, Assert.Single(Drain(subscription)).Quality);
        SourceTiming timing = _poller.TimingOf(source.Id)!;
        Assert.Equal(HealthStatus.Degraded, timing.Status);
        Assert.Equal([ReadClass.Late], timing.LastReadClasses);
        Assert.Equal("error: socket reset", timing.LastReadFailure);
        Assert.False(_poller.IsConnectionDown);
    }

    [Fact]
    public async Task Pass_ItemError_DegradedNamingTheLeafWhileItLasts()
    {
        _plc.AddLeaf("DB.A", 1);
        _plc.AddLeaf("DB.B", 2);
        await _poller.StartAsync(Ct);
        S7PlusDataSource source = Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A", "DB.B");
        await using PollSubscription subscription = await _poller.SubscribeAsync(source, Ct);
        await PassAsync();

        _plc.Values["DB.A"] = LeafValue.Bad("0x8104");
        await AdvanceToPassAsync(TimeSpan.FromSeconds(1));
        await AdvanceToPassAsync(TimeSpan.FromSeconds(1));

        SourceTiming timing = _poller.TimingOf(source.Id)!;
        Assert.Equal(HealthStatus.Degraded, timing.Status);
        Assert.Equal(["DB.A (0x8104)"], timing.BadLeaves);
        Assert.Null(timing.LastReadFailure);

        _plc.Values["DB.A"] = LeafValue.Ok(1);
        await AdvanceToPassAsync(TimeSpan.FromSeconds(1));

        timing = _poller.TimingOf(source.Id)!;
        Assert.Empty(timing.BadLeaves);
        Assert.Equal(HealthStatus.Healthy, timing.Status);
    }

    [Fact]
    public async Task Unsubscribe_DuringPass_DoesNotThrowAndStopsReadingItsLeaves()
    {
        _plc.AddLeaf("DB.A", 1);
        _plc.AddLeaf("DB.B", 2);
        await _poller.StartAsync(Ct);
        S7PlusDataSource x = Source("X", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A");
        S7PlusDataSource y = Source("Y", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.B");
        await using PollSubscription xSubscription = await _poller.SubscribeAsync(x, Ct);
        await PassAsync();
        PollSubscription ySubscription = await _poller.SubscribeAsync(y, Ct);
        await PassAsync();
        Drain(xSubscription);
        Drain(ySubscription);

        _plc.Values["DB.A"] = LeafValue.Ok(10);
        FakeS7PlusPlc.Hold hold = _plc.HoldNextRead();
        _time.Advance(TimeSpan.FromSeconds(1));
        await hold.Entered.Task.WaitAsync(SafetyTimeout, Ct);
        await ySubscription.DisposeAsync();
        hold.Release.SetResult();
        await PassAsync();

        Assert.Equal(["DB.A", "DB.B"], _plc.Reads.Last().Order(StringComparer.Ordinal));
        Assert.Equal(10, Assert.Single(Drain(xSubscription)).Value);
        Assert.Empty(await ReadToEndAsync(ySubscription));
        Assert.Null(_poller.TimingOf(y.Id));

        await AdvanceToPassAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(["DB.A"], _plc.Reads.Last());
    }

    [Fact]
    public async Task ProgramMarkerChanged_ReResolvesAndReemits()
    {
        _plc.AddLeaf("DB.A", 1);
        _plc.AddStructure("DB.S", ("x", 3));
        await _poller.StartAsync(Ct);
        await using PollSubscription subscription = await _poller.SubscribeAsync(
            Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A", "DB.S"),
            Ct
        );
        await PassAsync();
        Drain(subscription);
        int resolvedBefore = _plc.ResolveCount;

        // A download added a field to the structure; nothing else changed.
        _plc.AddStructure("DB.S", ("x", 3), ("y", 4));
        _plc.Marker = "marker-2";
        await AdvanceToPassAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(1, _plc.InvalidateCount);
        Assert.Equal(resolvedBefore + 2, _plc.ResolveCount);
        List<VariableUpdate> updates = Drain(subscription);
        Assert.Equal(["DB.A", "DB.S"], updates.Select(u => u.Variable.Path));
        Dictionary<string, object?> structure = Assert.IsType<Dictionary<string, object?>>(updates[1].Value);
        Assert.Equal(4, structure["y"]);

        await AdvanceToPassAsync(TimeSpan.FromSeconds(1));
        Assert.Empty(Drain(subscription));
        Assert.Equal(1, _plc.InvalidateCount);
    }

    [Fact]
    public async Task ConnectionDown_EmitsBadOnceAndUnhealthy_ThenRecoversAndChecksMarker()
    {
        _plc.AddLeaf("DB.A", 1);
        _plc.AddStructure("DB.S", ("x", 3));
        await _poller.StartAsync(Ct);
        S7PlusDataSource source = Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A", "DB.S");
        await using PollSubscription subscription = await _poller.SubscribeAsync(source, Ct);
        await PassAsync();
        Drain(subscription);

        _plc.IsConnected = false;
        await AdvanceToPassAsync(TimeSpan.FromSeconds(1));

        List<VariableUpdate> down = Drain(subscription);
        Assert.Equal(["DB.A", "DB.S"], down.Select(u => u.Variable.Path));
        Assert.All(down, u => Assert.Equal((null, DataQuality.Bad), (u.Value, u.Quality)));
        Assert.Equal(HealthStatus.Unhealthy, _poller.TimingOf(source.Id)!.Status);
        Assert.False(_poller.IsBroken);

        await AdvanceToPassAsync(TimeSpan.FromSeconds(1));
        Assert.Empty(Drain(subscription));
        Assert.Equal(HealthStatus.Unhealthy, _poller.TimingOf(source.Id)!.Status);

        _plc.IsConnected = true;
        _plc.Marker = "marker-2";
        await AdvanceToPassAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(1, _plc.InvalidateCount);
        List<VariableUpdate> up = Drain(subscription);
        Assert.Equal(["DB.A", "DB.S"], up.Select(u => u.Variable.Path));
        Assert.All(up, u => Assert.Equal(DataQuality.Good, u.Quality));
        Assert.Equal(HealthStatus.Healthy, _poller.TimingOf(source.Id)!.Status);
    }

    [Fact]
    public async Task ReconnectBetweenPasses_ChecksMarkerAtTheNextPass()
    {
        _plc.AddLeaf("DB.A", 1);
        await _poller.StartAsync(Ct);
        await using PollSubscription subscription = await _poller.SubscribeAsync(
            Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A"),
            Ct
        );
        await PassAsync();
        int markerReads = _plc.MarkerReads;

        // No pass ever sees the connection down.
        _plc.Reconnect();
        _plc.Marker = "marker-2";
        await AdvanceToPassAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(markerReads + 1, _plc.MarkerReads);
        Assert.Equal(1, _plc.InvalidateCount);

        await AdvanceToPassAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(markerReads + 1, _plc.MarkerReads);
    }

    [Fact]
    public async Task ConnectionLost_CompletesSubscribersWithError_IsBroken()
    {
        _plc.AddLeaf("DB.A", 1);
        _plc.AddLeaf("DB.B", 2);
        await _poller.StartAsync(Ct);
        await using PollSubscription x = await _poller.SubscribeAsync(
            Source("X", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A"),
            Ct
        );
        await PassAsync();
        await using PollSubscription y = await _poller.SubscribeAsync(
            Source("Y", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.B"),
            Ct
        );
        await PassAsync();

        S7PlusConnectionLostException lost = new("lost", new InvalidOperationException("access denied"));
        _plc.ReadFailure = lost;
        _time.Advance(TimeSpan.FromSeconds(1));

        // The values already sent are still read, then the stream ends with the failure.
        Assert.Same(lost, await Assert.ThrowsAsync<S7PlusConnectionLostException>(() => ReadToEndAsync(x)));
        Assert.Same(lost, await Assert.ThrowsAsync<S7PlusConnectionLostException>(() => ReadToEndAsync(y)));
        Assert.True(_poller.IsBroken);
    }

    [Fact]
    public async Task WithPlc_NonTransientDriverFailure_IsBroken()
    {
        await _poller.StartAsync(Ct);
        S7CommPlusLegitimationException failure = new("Legitimate", "x", 1, false, "access denied");

        S7PlusConnectionLostException lost = await Assert.ThrowsAsync<S7PlusConnectionLostException>(() =>
            _poller.WithPlcAsync<int>((_, _) => throw failure, Ct)
        );

        Assert.Same(failure, lost.InnerException);
        Assert.True(_poller.IsBroken);
    }

    [Fact]
    public async Task TimingOf_ReflectsTracker()
    {
        _plc.AddLeaf("DB.A", 1);
        _plc.ReadDuration = TimeSpan.FromMilliseconds(2_500);
        await _poller.StartAsync(Ct);
        S7PlusDataSource source = Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A");
        Assert.Null(_poller.TimingOf(source.Id));
        await using PollSubscription subscription = await _poller.SubscribeAsync(source, Ct);

        for (int i = 0; i < 3; i++)
        {
            await ReadStartAsync();
            _time.Advance(_plc.ReadDuration);
            await PassAsync();
        }

        Assert.Equal(HealthStatus.Degraded, _poller.TimingOf(source.Id)!.Status);

        await ReadStartAsync();
        _time.Advance(_plc.ReadDuration);
        await PassAsync();

        SourceTiming timing = _poller.TimingOf(source.Id)!;
        Assert.Equal(HealthStatus.Unhealthy, timing.Status);
        Assert.Equal(Enumerable.Repeat(TimeSpan.FromMilliseconds(2_500), 3), timing.LastRefreshPeriods);
        Assert.Equal(TimeSpan.FromMilliseconds(2_500), timing.LastPassDuration);
        Assert.Equal(1, timing.TagCount);
        Assert.Empty(timing.UnknownPaths);
    }

    [Fact]
    public async Task ReadStuck_StaleBeyondMaxIsDegraded_BeyondThreeMaxUnhealthy()
    {
        _plc.AddLeaf("DB.A", 1);
        await _poller.StartAsync(Ct);
        S7PlusDataSource source = Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A");
        await using PollSubscription subscription = await _poller.SubscribeAsync(source, Ct);
        await PassAsync();

        FakeS7PlusPlc.Hold hold = _plc.HoldNextRead();
        _time.Advance(TimeSpan.FromSeconds(1));
        await hold.Entered.Task.WaitAsync(SafetyTimeout, Ct);
        Assert.Equal(HealthStatus.Healthy, _poller.TimingOf(source.Id)!.Status);

        _time.Advance(TimeSpan.FromMilliseconds(1_500));
        SourceTiming stale = _poller.TimingOf(source.Id)!;
        Assert.Equal(HealthStatus.Degraded, stale.Status);
        Assert.Equal(TimeSpan.FromMilliseconds(2_500), stale.SinceLastRead);

        _time.Advance(TimeSpan.FromSeconds(4));
        Assert.Equal(HealthStatus.Unhealthy, _poller.TimingOf(source.Id)!.Status);

        hold.Release.SetResult();
        await PassAsync();
        Assert.Equal(TimeSpan.Zero, _poller.TimingOf(source.Id)!.SinceLastRead);
    }

    [Fact]
    public async Task NoReadYet_OlderThanMax_NotHealthy()
    {
        _plc.AddLeaf("DB.A", 1);
        await _poller.StartAsync(Ct);
        FakeS7PlusPlc.Hold hold = _plc.HoldNextRead();
        S7PlusDataSource source = Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A");
        await using PollSubscription subscription = await _poller.SubscribeAsync(source, Ct);
        await hold.Entered.Task.WaitAsync(SafetyTimeout, Ct);

        _time.Advance(TimeSpan.FromSeconds(3));

        Assert.Equal(HealthStatus.Degraded, _poller.TimingOf(source.Id)!.Status);
        hold.Release.SetResult();
        await PassAsync();
    }

    [Fact]
    public async Task SubscribeStillResolving_OlderThanMax_NotHealthy()
    {
        _plc.AddLeaf("DB.A", 1);
        _plc.AddLeaf("DB.B", 2);
        await _poller.StartAsync(Ct);
        FakeS7PlusPlc.Hold hold = _plc.HoldNextRead();
        await using PollSubscription x = await _poller.SubscribeAsync(
            Source("X", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10), "DB.A"),
            Ct
        );
        await hold.Entered.Task.WaitAsync(SafetyTimeout, Ct);

        // Y waits for the PLC to resolve its variables: no group yet, but a subscriber waiting for values.
        S7PlusDataSource y = Source("Y", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.B");
        Task<PollSubscription> subscribing = _poller.SubscribeAsync(y, Ct);
        SourceTiming? waiting = _poller.TimingOf(y.Id);
        Assert.Equal(HealthStatus.Healthy, waiting?.Status);

        _time.Advance(TimeSpan.FromSeconds(3));
        SourceTiming late = _poller.TimingOf(y.Id)!;
        Assert.Equal(HealthStatus.Degraded, late.Status);
        Assert.Equal(TimeSpan.FromSeconds(3), late.SinceLastRead);

        _time.Advance(TimeSpan.FromSeconds(4));
        Assert.Equal(HealthStatus.Unhealthy, _poller.TimingOf(y.Id)!.Status);

        hold.Release.SetResult();
        await using PollSubscription ySubscription = await subscribing.WaitAsync(SafetyTimeout, Ct);
        await PassAsync();
        await PassAsync();
        Assert.Equal(TimeSpan.Zero, _poller.TimingOf(y.Id)!.SinceLastRead);
    }

    [Theory]
    [InlineData(-3600)]
    [InlineData(3600)]
    public async Task WallClockSteps_ScheduleAndHealthUnaffected(int stepSeconds)
    {
        SteppedTimeProvider time = new(_time);
        FakeS7PlusPlc plc = new(_time);
        plc.AddLeaf("DB.A", 1);
        SemaphoreSlim passes = new(0);
        await using (
            S7PlusPoller poller = new(
                plc,
                time,
                new S7PlusMetrics(_services.GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>()),
                NullLogger.Instance
            )
        )
        {
            poller.PassCompleted += () => passes.Release();
            await poller.StartAsync(Ct);
            S7PlusDataSource source = Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A");
            await using PollSubscription subscription = await poller.SubscribeAsync(source, Ct);
            Assert.True(await passes.WaitAsync(SafetyTimeout, Ct));

            time.Offset = TimeSpan.FromSeconds(stepSeconds);

            for (int i = 0; i < 3; i++)
            {
                _time.Advance(TimeSpan.FromSeconds(1));
                Assert.True(await passes.WaitAsync(SafetyTimeout, Ct), "The poller did not complete a pass.");
            }

            SourceTiming timing = poller.TimingOf(source.Id)!;
            Assert.Equal(HealthStatus.Healthy, timing.Status);
            Assert.Equal(Enumerable.Repeat(TimeSpan.FromSeconds(1), 3), timing.LastRefreshPeriods);
            Assert.Equal(4, plc.Reads.Count);
        }

        Assert.True(plc.MaxConcurrentCalls <= 1, $"{plc.MaxConcurrentCalls} callers used the PLC at the same time.");
    }

    [Fact]
    public async Task ParticipantsAndLeafPaths_AreThoseOfOtherGroups()
    {
        _plc.AddLeaf("DB.A", 1);
        _plc.AddLeaf("DB.B", 2);
        _plc.AddStructure("DB.S", ("x", 3), ("y", 4));
        await _poller.StartAsync(Ct);
        S7PlusDataSource x = Source("X", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A");
        S7PlusDataSource y = Source("Y", TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(3), "DB.B", "DB.S");
        await using PollSubscription xSubscription = await _poller.SubscribeAsync(x, Ct);
        await using PollSubscription ySubscription = await _poller.SubscribeAsync(y, Ct);

        PollBudgetParticipant participant = Assert.Single(_poller.Participants(x.Id));
        Assert.Equal(
            new PollBudgetParticipant("Y", TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(3), false),
            participant
        );
        Assert.Equal(["DB.B", "DB.S.x", "DB.S.y"], _poller.LeafPathsExcept(x.Id).Order(StringComparer.Ordinal));
        Assert.Equal(["DB.A"], _poller.LeafPathsExcept(y.Id));
    }

    [Fact]
    public async Task IsPlcRunning_FreshCachedState_AnswersWhileAPassRuns()
    {
        _plc.AddLeaf("DB.A", 1);
        await _poller.StartAsync(Ct);
        FakeS7PlusPlc.Hold hold = _plc.HoldNextRead();
        await using PollSubscription subscription = await _poller.SubscribeAsync(
            Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A"),
            Ct
        );
        await hold.Entered.Task.WaitAsync(SafetyTimeout, Ct);

        Task<bool> running = _poller.IsPlcRunningAsync(TimeSpan.FromSeconds(5), Ct);

        Assert.True(running.IsCompletedSuccessfully);
        Assert.True(await running);
        Assert.Equal(1, _plc.RunningReads);
        hold.Release.SetResult();
        await PassAsync();
    }

    [Fact]
    public async Task IsPlcRunning_StaleCache_WaitsForTheGateBeforeItsTimeoutStarts()
    {
        _plc.AddLeaf("DB.A", 1);
        await _poller.StartAsync(Ct);
        FakeS7PlusPlc.Hold hold = _plc.HoldNextRead();
        await using PollSubscription subscription = await _poller.SubscribeAsync(
            Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A"),
            Ct
        );
        await hold.Entered.Task.WaitAsync(SafetyTimeout, Ct);
        _time.Advance(S7PlusPoller.CpuStateMaxAge + TimeSpan.FromSeconds(1));

        Task<bool> running = _poller.IsPlcRunningAsync(TimeSpan.FromSeconds(5), Ct);
        _time.Advance(TimeSpan.FromSeconds(10));
        Assert.False(running.IsCompleted);

        hold.Release.SetResult();
        Assert.True(await running.WaitAsync(SafetyTimeout, Ct));
        await PassAsync();
    }

    [Fact]
    public async Task CpuState_IsRefreshedByTheLoopWithTheMarkerCheck()
    {
        _plc.AddLeaf("DB.A", 1);
        await _poller.StartAsync(Ct);
        await using PollSubscription subscription = await _poller.SubscribeAsync(
            Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A"),
            Ct
        );
        await PassAsync();
        _plc.IsRunning = false;

        await AdvanceToPassAsync(TimeSpan.FromSeconds(1));
        Assert.True(await _poller.IsPlcRunningAsync(TimeSpan.FromSeconds(5), Ct));

        await AdvanceToPassAsync(S7PlusPoller.ProgramMarkerPeriod);
        Assert.False(await _poller.IsPlcRunningAsync(TimeSpan.FromSeconds(5), Ct));
        Assert.Equal(2, _plc.RunningReads);
    }

    [Fact]
    public async Task Dispose_DuringPass_CompletesSubscribersAndDisposesPlc()
    {
        _plc.AddLeaf("DB.A", 1);
        await _poller.StartAsync(Ct);
        FakeS7PlusPlc.Hold hold = _plc.HoldNextRead();
        PollSubscription subscription = await _poller.SubscribeAsync(
            Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A"),
            Ct
        );
        await hold.Entered.Task.WaitAsync(SafetyTimeout, Ct);

        await _poller.DisposeAsync().AsTask().WaitAsync(SafetyTimeout, Ct);

        Assert.Empty(await ReadToEndAsync(subscription));
        Assert.True(_plc.IsDisposed);
        await subscription.DisposeAsync();
    }

    [Fact]
    public async Task Dispose_DuringMarkerCheck_StopsCleanly()
    {
        _plc.AddLeaf("DB.A", 1);
        await _poller.StartAsync(Ct);
        PollSubscription subscription = await _poller.SubscribeAsync(
            Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A"),
            Ct
        );
        await PassAsync();
        Drain(subscription);
        FakeS7PlusPlc.Hold hold = _plc.HoldNextMarkerRead();
        _time.Advance(S7PlusPoller.ProgramMarkerPeriod);
        await hold.Entered.Task.WaitAsync(SafetyTimeout, Ct);

        await _poller.DisposeAsync().AsTask().WaitAsync(SafetyTimeout, Ct);

        Assert.Empty(await ReadToEndAsync(subscription));
        Assert.False(_poller.IsBroken);
        Assert.Equal(0, _log.Count(LogLevel.Error));
        await subscription.DisposeAsync();
    }

    [Fact]
    public async Task MarkerCheckFails_RetriedAfterThePeriodNotEveryPass()
    {
        _plc.AddLeaf("DB.A", 1);
        await _poller.StartAsync(Ct);
        await using PollSubscription subscription = await _poller.SubscribeAsync(
            Source("Press", TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(1), "DB.A"),
            Ct
        );
        await PassAsync();
        int markerReads = _plc.MarkerReads;
        _plc.MarkerFailure = new S7CommPlusConnectionException("GetPlcStructureXml", "x", 1, true, "busy");

        await AdvanceToPassAsync(S7PlusPoller.ProgramMarkerPeriod);
        Assert.Equal(markerReads + 1, _plc.MarkerReads);

        // Passes go on every 100 ms; the failed check is not repeated with each.
        for (int i = 0; i < 20; i++)
        {
            await AdvanceToPassAsync(TimeSpan.FromMilliseconds(100));
        }

        Assert.Equal(markerReads + 1, _plc.MarkerReads);
        Assert.Equal(1, _log.Count(LogLevel.Warning));

        _plc.MarkerFailure = null;
        _plc.Marker = "marker-2";
        await AdvanceToPassAsync(S7PlusPoller.ProgramMarkerPeriod);
        Assert.Equal(markerReads + 2, _plc.MarkerReads);
        Assert.Equal(1, _plc.InvalidateCount);
    }

    [Fact]
    public async Task StartAsync_ConnectFails_Throws()
    {
        InvalidOperationException failure = new("unreachable");
        _plc.ConnectFailure = failure;

        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => _poller.StartAsync(Ct)));
    }

    private static S7PlusDataSource Source(string name, TimeSpan poll, TimeSpan max, params string[] paths)
    {
        S7PlusDataSource source = S7PlusDataSource.Create(
            name,
            S7PlusDataSourceConfiguration.Create("plc.local", S7PlusSecurityMode.Auto, "", Secret.Empty, poll, max)
        );

        foreach (string path in paths)
        {
            source.AddVariableEndpoint(S7PlusDataSourceVariable.Create(path));
        }

        return source;
    }

    private static List<VariableUpdate> Drain(PollSubscription subscription)
    {
        List<VariableUpdate> updates = [];

        while (subscription.Updates.TryRead(out VariableUpdate? update))
        {
            updates.Add(update);
        }

        return updates;
    }

    /// <summary>Reads until the stream completes; throws what it completed with.</summary>
    private static async Task<List<VariableUpdate>> ReadToEndAsync(PollSubscription subscription)
    {
        List<VariableUpdate> updates = [];

        while (await subscription.Updates.WaitToReadAsync(Ct).AsTask().WaitAsync(SafetyTimeout, Ct))
        {
            updates.AddRange(Drain(subscription));
        }

        return updates;
    }

    private async Task PassAsync() =>
        Assert.True(await _passes.WaitAsync(SafetyTimeout, Ct), "The poller did not complete a pass.");

    private async Task ReadStartAsync() =>
        Assert.True(await _plc.ReadStarted.WaitAsync(SafetyTimeout, Ct), "The poller did not start a read.");

    private async Task AdvanceToPassAsync(TimeSpan by)
    {
        _time.Advance(by);
        await PassAsync();
    }
}
