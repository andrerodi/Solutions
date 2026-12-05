using System.Diagnostics.Metrics;
using AndRod.Solutions.Infrastructure.FlowStatistics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace AndRod.Solutions.Infrastructure.Tests.FlowStatistics;

/// <summary>
/// <see cref="FlowCounter"/> over meters named like the real ones. The listener sees every meter of the process, so
/// each test uses ids of its own.
/// </summary>
public sealed class FlowCounterTests : IDisposable
{
    private readonly ServiceProvider _services = new ServiceCollection().AddMetrics().BuildServiceProvider();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 5, 8, 0, 0, TimeSpan.Zero));
    private readonly Counter<long> _opcUaReceived;
    private readonly Counter<long> _s7Received;
    private readonly Counter<long> _forwarded;
    private readonly Counter<long> _published;
    private readonly Counter<long> _failed;
    private readonly FlowCounter _counter;
    private readonly Guid _id = Guid.CreateVersion7();

    public FlowCounterTests()
    {
        IMeterFactory factory = _services.GetRequiredService<IMeterFactory>();
        _opcUaReceived = factory.Create("AndRod.Solutions.OpcUa").CreateCounter<long>("androd.opcua.datapoints.received");
        _s7Received = factory.Create("AndRod.Solutions.S7Plus").CreateCounter<long>("androd.s7plus.datapoints.received");
        _forwarded = factory.Create("AndRod.Solutions.Routes").CreateCounter<long>("androd.route.datapoints.forwarded");
        Meter mqtt = factory.Create("AndRod.Solutions.Mqtt");
        _published = mqtt.CreateCounter<long>("androd.mqtt.datapoints.published");
        _failed = mqtt.CreateCounter<long>("androd.mqtt.datapoints.failed");

        _counter = new FlowCounter(_time);
    }

    public void Dispose()
    {
        _counter.Dispose();
        _services.Dispose();
    }

    [Fact]
    public void Find_BeforeAnything_IsNull()
    {
        _counter.Update();

        Assert.Null(_counter.Find(FlowPart.Source, _id));
    }

    [Fact]
    public void Update_CountsTheDataPointsOfEachPartByItsId()
    {
        Guid other = Guid.CreateVersion7();

        _opcUaReceived.Add(3, Source(_id), new("androd.data_point.quality", "good"));
        _s7Received.Add(2, Source(other));
        _forwarded.Add(1, new KeyValuePair<string, object?>("androd.route.id", _id.ToString()));
        _published.Add(4, Target(_id));
        _failed.Add(5, Target(_id), new("error.type", "not_connected"));
        _counter.Update();

        Assert.Equal(3, _counter.Find(FlowPart.Source, _id)?.Total);
        Assert.Equal(2, _counter.Find(FlowPart.Source, other)?.Total);
        Assert.Equal(1, _counter.Find(FlowPart.Route, _id)?.Total);
        Assert.Equal(4, _counter.Find(FlowPart.Target, _id)?.Total);
        Assert.Equal(5, _counter.Find(FlowPart.Target, _id)?.Failed);
    }

    [Fact]
    public void Update_TheRateIsAveragedOverTheWindowAndFallsToZeroWhenNothingFlows()
    {
        _published.Add(10, Target(_id));
        _time.Advance(TimeSpan.FromSeconds(1));
        _counter.Update();
        Assert.Equal(10, _counter.Find(FlowPart.Target, _id)?.Rate);

        for (int i = 0; i < 4; i++)
        {
            _published.Add(10, Target(_id));
            _time.Advance(TimeSpan.FromSeconds(1));
            _counter.Update();
        }

        Assert.Equal(10, _counter.Find(FlowPart.Target, _id)?.Rate);

        for (int i = 0; i < 5; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            _counter.Update();
        }

        Assert.Equal(new FlowCount(50, 0, 0), _counter.Find(FlowPart.Target, _id));
    }

    [Fact]
    public void Update_RaisesUpdatedOnlyWhenSomethingChanged()
    {
        int raised = 0;
        _counter.Updated += () => raised++;

        _forwarded.Add(1, new KeyValuePair<string, object?>("androd.route.id", _id.ToString()));
        _time.Advance(TimeSpan.FromSeconds(1));
        _counter.Update();
        Assert.Equal(1, raised);

        // The rate falls to 0 once the window has passed; after that nothing changes any more.
        for (int i = 0; i < 10; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            _counter.Update();
        }

        int settled = raised;
        _time.Advance(TimeSpan.FromSeconds(1));
        _counter.Update();

        Assert.Equal(settled, raised);
        Assert.Equal(0, _counter.Find(FlowPart.Route, _id)?.Rate);
    }

    [Fact]
    public void Update_IgnoresCountersOfOtherMeters()
    {
        Counter<long> foreign = _services
            .GetRequiredService<IMeterFactory>()
            .Create("Someone.Else")
            .CreateCounter<long>("androd.mqtt.datapoints.published");

        foreign.Add(1, Target(_id));
        _counter.Update();

        Assert.Null(_counter.Find(FlowPart.Target, _id));
    }

    private static KeyValuePair<string, object?> Source(Guid id) => new("androd.data_source.id", id.ToString());

    private static KeyValuePair<string, object?> Target(Guid id) => new("androd.data_target.id", id.ToString());
}
