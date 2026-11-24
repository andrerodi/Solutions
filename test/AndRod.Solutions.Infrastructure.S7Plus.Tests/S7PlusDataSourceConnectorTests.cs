using System.Diagnostics.Metrics;
using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Base.Domain.ValueObjects;
using AndRod.Solutions.Domain.DataPoints;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Domain.DataSources.S7Plus;
using AndRod.Solutions.Infrastructure.S7Plus.Polling;
using AndRod.Solutions.Infrastructure.S7Plus.Tests.Polling;
using Ardalis.Result;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using SharedLease = AndRod.Solutions.Application.Connections.SharedSessionPool<
    AndRod.Solutions.Infrastructure.S7Plus.Polling.S7PlusPlcKey,
    AndRod.Solutions.Infrastructure.S7Plus.Polling.S7PlusPoller
>.Lease;

namespace AndRod.Solutions.Infrastructure.S7Plus.Tests;

/// <summary>
/// The connector and factory over a real pool and poller, with an in-memory PLC in fake time. No test sleeps: they
/// advance the fake time and wait for the poller's pass signal (with a timeout only as a safety net).
/// </summary>
public sealed class S7PlusDataSourceConnectorTests : IAsyncLifetime
{
    private static readonly TimeSpan SafetyTimeout = TimeSpan.FromSeconds(10);
    private static readonly DateTimeOffset Start = new(2026, 11, 24, 8, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _time = new(Start);
    private readonly FakeS7PlusPlc _plc;
    private readonly ServiceProvider _services = new ServiceCollection().AddMetrics().BuildServiceProvider();
    private readonly S7PlusPollerPool _pool;
    private readonly S7PlusDataSourceConnectorFactory _factory;
    private readonly SemaphoreSlim _passes = new(0);
    private int _plcsCreated;

    public S7PlusDataSourceConnectorTests()
    {
        _plc = new FakeS7PlusPlc(_time);
        S7PlusMetrics metrics = new(_services.GetRequiredService<IMeterFactory>());
        _pool = new S7PlusPollerPool(
            metrics,
            _time,
            NullLoggerFactory.Instance,
            _ =>
            {
                Interlocked.Increment(ref _plcsCreated);
                return _plc;
            }
        );
        _factory = new S7PlusDataSourceConnectorFactory(_pool, _time, NullLoggerFactory.Instance);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await _pool.DisposeAsync();
        await _services.DisposeAsync();
    }

    [Fact]
    public void Factory_CanCreate_OnlyS7Plus()
    {
        Assert.True(_factory.CanCreate(Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2))));
        Assert.False(_factory.CanCreate(OpcUaDataSource.Create("Line 1")));
        Assert.Throws<ArgumentException>(() => _factory.Create(OpcUaDataSource.Create("Line 1")));
    }

    [Fact]
    public async Task Connector_MapsUpdateToDataPoint()
    {
        _plc.AddLeaf("DB.A", 42);
        S7PlusDataSource source = Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A");
        await using IDataSourceConnector connector = _factory.Create(source);
        Assert.True((await connector.ConnectAsync(Ct)).IsSuccess);

        await using IAsyncEnumerator<DataPoint> points = connector.SubscribeAsync(Ct).GetAsyncEnumerator(Ct);
        Assert.True(await points.MoveNextAsync().AsTask().WaitAsync(SafetyTimeout, Ct));

        DataPoint point = points.Current;
        S7PlusDataSourceVariable variable = source.S7PlusVariableEndpoints.Single();
        Assert.Equal(
            new DataPoint(source.Id, "Press", variable.Id, variable.Name, "DB.A", 42, Start, Start, DataQuality.Good),
            point
        );
    }

    [Fact]
    public async Task Subscribe_Disconnect_EndsStream()
    {
        _plc.AddLeaf("DB.A", 42);
        S7PlusDataSource source = Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A");
        await using IDataSourceConnector connector = _factory.Create(source);
        await connector.ConnectAsync(Ct);
        await using IAsyncEnumerator<DataPoint> points = connector.SubscribeAsync(Ct).GetAsyncEnumerator(Ct);
        Assert.True(await points.MoveNextAsync().AsTask().WaitAsync(SafetyTimeout, Ct));

        await connector.DisconnectAsync(Ct);

        Assert.False(await points.MoveNextAsync().AsTask().WaitAsync(SafetyTimeout, Ct));
        Assert.False(connector.IsConnected);
    }

    [Fact]
    public async Task Subscribe_NotConnected_Throws()
    {
        await using IDataSourceConnector connector = _factory.Create(
            Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2))
        );

        Assert.Throws<InvalidOperationException>(() => connector.SubscribeAsync(Ct));
    }

    [Fact]
    public async Task Connect_PlcFails_Unavailable()
    {
        _plc.ConnectFailure = new IOException("no route");
        await using IDataSourceConnector connector = _factory.Create(
            Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2))
        );

        Result result = await connector.ConnectAsync(Ct);

        Assert.Equal(ResultStatus.Unavailable, result.Status);
        Assert.Equal(["Could not connect to PLC 'plc.local': no route"], result.Errors);
        Assert.False(connector.IsConnected);
    }

    [Fact]
    public async Task Read_ReturnsCurrentValues()
    {
        _plc.AddLeaf("DB.A", 7);
        S7PlusDataSource source = Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A", "DB.Gone");
        await using IDataSourceConnector connector = _factory.Create(source);
        await connector.ConnectAsync(Ct);

        Result<IReadOnlyList<DataPoint>> result = await connector.ReadAsync(Ct);

        Assert.True(result.IsSuccess);
        Assert.Equal(
            [("DB.A", (object?)7, DataQuality.Good), ("DB.Gone", null, DataQuality.Bad)],
            result.Value.Select(p => (p.Path, p.Value, p.Quality))
        );
    }

    [Fact]
    public async Task CheckHealth_NotConnected_Unhealthy()
    {
        await using IDataSourceConnector connector = _factory.Create(
            Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2))
        );

        HealthCheckResult health = await connector.CheckHealthAsync(Ct);

        Assert.Equal((HealthStatus.Unhealthy, "Not connected to PLC 'plc.local'."), (health.Status, health.Description));
    }

    [Fact]
    public async Task CheckHealth_NoGroup_HealthyNoTags()
    {
        await using IDataSourceConnector connector = _factory.Create(
            Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A")
        );
        await connector.ConnectAsync(Ct);

        HealthCheckResult health = await connector.CheckHealthAsync(Ct);

        Assert.Equal((HealthStatus.Healthy, "Connected; no tags polled."), (health.Status, health.Description));
    }

    [Fact]
    public async Task CheckHealth_CpuStopped_Degraded()
    {
        _plc.IsRunning = false;
        await using IDataSourceConnector connector = _factory.Create(
            Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2))
        );
        await connector.ConnectAsync(Ct);

        HealthCheckResult health = await connector.CheckHealthAsync(Ct);

        Assert.Equal((HealthStatus.Degraded, "PLC 'plc.local' is not in RUN."), (health.Status, health.Description));
    }

    [Fact]
    public async Task CheckHealth_ThreeLate_UnhealthyWithMessage()
    {
        _plc.AddLeaf("DB.A", 1);
        S7PlusDataSource source = Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A");
        await using IDataSourceConnector connector = _factory.Create(source);
        await connector.ConnectAsync(Ct);
        await using SharedLease observer = await ObservePassesAsync(source);
        await using IAsyncEnumerator<DataPoint> points = connector.SubscribeAsync(Ct).GetAsyncEnumerator(Ct);
        Assert.True(await points.MoveNextAsync().AsTask().WaitAsync(SafetyTimeout, Ct));
        await PassAsync();

        for (int late = 0; late < 3; late++)
        {
            _time.Advance(TimeSpan.FromSeconds(3));
            await PassAsync();
        }

        HealthCheckResult health = await connector.CheckHealthAsync(Ct);

        Assert.Equal(HealthStatus.Unhealthy, health.Status);
        Assert.Equal(
            "Values are read every 3.0 s; the max poll interval is 2.0 s (1 tags, read takes 0 ms).",
            health.Description
        );
        Assert.Equal(1000.0, health.Data["pollIntervalMs"]);
        Assert.Equal(2000.0, health.Data["maxPollIntervalMs"]);
        Assert.Equal(new[] { 3000.0, 3000.0, 3000.0 }, (double[])health.Data["lastRefreshPeriodsMs"]);
        Assert.Equal(0.0, health.Data["lastPassMs"]);
        Assert.Equal(1, health.Data["tagCount"]);
    }

    [Fact]
    public async Task CheckHealth_TimedOutRead_DegradedSaysWhy()
    {
        _plc.AddLeaf("DB.A", 1);
        S7PlusDataSource source = Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A");
        await using IDataSourceConnector connector = _factory.Create(source);
        await connector.ConnectAsync(Ct);
        await using SharedLease observer = await ObservePassesAsync(source);
        await using IAsyncEnumerator<DataPoint> points = connector.SubscribeAsync(Ct).GetAsyncEnumerator(Ct);
        Assert.True(await points.MoveNextAsync().AsTask().WaitAsync(SafetyTimeout, Ct));
        await PassAsync();

        _plc.Values["DB.A"] = AndRod.Solutions.Infrastructure.S7Plus.Values.LeafValue.Bad("timeout");
        _time.Advance(TimeSpan.FromSeconds(1));
        await PassAsync();

        HealthCheckResult health = await connector.CheckHealthAsync(Ct);

        Assert.Equal(HealthStatus.Degraded, health.Status);
        Assert.StartsWith("The latest read failed (timeout).", health.Description);
        Assert.Contains("1 later than the max poll interval", health.Description);
        Assert.Equal("timeout", health.Data["lastReadFailure"]);
    }

    [Fact]
    public async Task CheckHealth_NoReadForLongerThanMax_SaysHowOld()
    {
        _plc.AddLeaf("DB.A", 1);
        S7PlusDataSource source = Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A");
        await using IDataSourceConnector connector = _factory.Create(source);
        await connector.ConnectAsync(Ct);
        await using SharedLease observer = await ObservePassesAsync(source);
        await using IAsyncEnumerator<DataPoint> points = connector.SubscribeAsync(Ct).GetAsyncEnumerator(Ct);
        Assert.True(await points.MoveNextAsync().AsTask().WaitAsync(SafetyTimeout, Ct));
        await PassAsync();

        FakeS7PlusPlc.Hold hold = _plc.HoldNextRead();
        _time.Advance(TimeSpan.FromSeconds(1));
        await hold.Entered.Task.WaitAsync(SafetyTimeout, Ct);
        _time.Advance(TimeSpan.FromSeconds(6));

        HealthCheckResult health = await connector.CheckHealthAsync(Ct);
        hold.Release.SetResult();
        await PassAsync();

        Assert.Equal(
            (HealthStatus.Unhealthy, "No values read for 7.0 s; the max poll interval is 2.0 s."),
            (health.Status, health.Description)
        );
    }

    [Fact]
    public async Task CheckHealth_ConnectionDownAfterGoodReads_NotConnected()
    {
        _plc.AddLeaf("DB.A", 1);
        S7PlusDataSource source = Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A");
        await using IDataSourceConnector connector = _factory.Create(source);
        await connector.ConnectAsync(Ct);
        await using SharedLease observer = await ObservePassesAsync(source);
        await using IAsyncEnumerator<DataPoint> points = connector.SubscribeAsync(Ct).GetAsyncEnumerator(Ct);
        Assert.True(await points.MoveNextAsync().AsTask().WaitAsync(SafetyTimeout, Ct));
        await PassAsync();
        _time.Advance(TimeSpan.FromSeconds(1));
        await PassAsync();

        _plc.IsConnected = false;
        _time.Advance(TimeSpan.FromSeconds(1));
        await PassAsync();

        HealthCheckResult health = await connector.CheckHealthAsync(Ct);

        Assert.Equal(
            (HealthStatus.Unhealthy, "Not connected to PLC 'plc.local'; reconnecting."),
            (health.Status, health.Description)
        );
    }

    [Fact]
    public async Task CheckHealth_UnknownPath_DegradedNamesIt()
    {
        _plc.AddLeaf("DB.A", 1);
        S7PlusDataSource source = Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A", "DB.Gone");
        await using IDataSourceConnector connector = _factory.Create(source);
        await connector.ConnectAsync(Ct);
        await using IAsyncEnumerator<DataPoint> points = connector.SubscribeAsync(Ct).GetAsyncEnumerator(Ct);
        Assert.True(await points.MoveNextAsync().AsTask().WaitAsync(SafetyTimeout, Ct));

        HealthCheckResult health = await connector.CheckHealthAsync(Ct);

        Assert.Equal(HealthStatus.Degraded, health.Status);
        Assert.Contains("DB.Gone", health.Description);
    }

    [Fact]
    public async Task HealthConnector_SameKey_SharesPoller()
    {
        S7PlusDataSource source = Source("Press", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "DB.A");
        await using IDataSourceConnector route = _factory.Create(source);
        await using IDataSourceConnector health = _factory.Create(source);

        await route.ConnectAsync(Ct);
        await health.ConnectAsync(Ct);

        Assert.Equal(2, _pool.LeaseCount(S7PlusPlcKey.From(source.Configuration)));
        Assert.Equal(1, _plcsCreated);

        await health.DisposeAsync();
        Assert.Equal(1, _pool.LeaseCount(S7PlusPlcKey.From(source.Configuration)));
    }

    /// <summary>Joins the source's poller and counts its passes in <see cref="_passes"/>.</summary>
    private async Task<SharedLease> ObservePassesAsync(S7PlusDataSource source)
    {
        SharedLease lease = await _pool.AcquireAsync(source.Configuration, Ct);
        lease.Session.PassCompleted += () => _passes.Release();

        return lease;
    }

    private async Task PassAsync() =>
        Assert.True(await _passes.WaitAsync(SafetyTimeout, Ct), "The poller did not complete a pass.");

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
}
