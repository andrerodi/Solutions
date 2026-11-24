using System.Diagnostics.Metrics;
using AndRod.Solutions.Application.Behaviors;
using AndRod.Solutions.Base.Telemetry;
using Ardalis.Result;
using Mediator;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;

namespace AndRod.Solutions.Application.Tests.Behaviors;

/// <summary>The <c>androd.mediator.message.duration</c> measurements <see cref="LoggingBehavior{TMessage, TResponse}"/> records.</summary>
public sealed class LoggingBehaviorMetricsTests : IDisposable
{
    public sealed record Change : ICommand<Result>;

    public sealed record Find : IQuery<string>;

    private readonly ServiceProvider _services = new ServiceCollection().AddMetrics().BuildServiceProvider();
    private readonly IMeterFactory _meterFactory;
    private readonly MediatorMetrics _metrics;
    private readonly MetricCollector<double> _duration;

    public LoggingBehaviorMetricsTests()
    {
        _meterFactory = _services.GetRequiredService<IMeterFactory>();
        _metrics = new MediatorMetrics(_meterFactory);
        _duration = new MetricCollector<double>(
            _meterFactory,
            MediatorMetrics.METER_NAME,
            "androd.mediator.message.duration"
        );
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _duration.Dispose();
        _services.Dispose();
    }

    private LoggingBehavior<TMessage, TResponse> Behavior<TMessage, TResponse>()
        where TMessage : notnull, IMessage => new(NullLogger<LoggingBehavior<TMessage, TResponse>>.Instance, _metrics);

    private CollectedMeasurement<double> Single() => Assert.Single(_duration.GetMeasurementSnapshot());

    [Fact]
    public async Task SuccessfulCommand_IsTaggedWithMessageKindAndResult()
    {
        await Behavior<Change, Result>().Handle(new(), (_, _) => new(Result.Success()), Ct);

        CollectedMeasurement<double> measurement = Single();
        Assert.True(measurement.Value >= 0);
        Assert.Equal(nameof(Change), measurement.Tags[MediatorMetrics.TAG_MESSAGE]);
        Assert.Equal(MediatorMetrics.KIND_COMMAND, measurement.Tags[MediatorMetrics.TAG_KIND]);
        Assert.Equal("Ok", measurement.Tags[MediatorMetrics.TAG_RESULT]);
        Assert.False(measurement.Tags.ContainsKey(MetricConventions.TAG_ERROR_TYPE));
    }

    [Fact]
    public async Task FailedResult_CarriesItsStatusAsErrorType()
    {
        await Behavior<Change, Result>().Handle(new(), (_, _) => new(Result.Conflict("taken")), Ct);

        CollectedMeasurement<double> measurement = Single();
        Assert.Equal("Conflict", measurement.Tags[MediatorMetrics.TAG_RESULT]);
        Assert.Equal("Conflict", measurement.Tags[MetricConventions.TAG_ERROR_TYPE]);
    }

    [Fact]
    public async Task QueryWithoutResult_HasNoResultTag()
    {
        await Behavior<Find, string>().Handle(new(), (_, _) => new("found"), Ct);

        CollectedMeasurement<double> measurement = Single();
        Assert.Equal(MediatorMetrics.KIND_QUERY, measurement.Tags[MediatorMetrics.TAG_KIND]);
        Assert.False(measurement.Tags.ContainsKey(MediatorMetrics.TAG_RESULT));
        Assert.False(measurement.Tags.ContainsKey(MetricConventions.TAG_ERROR_TYPE));
    }

    [Fact]
    public async Task Exception_IsRecordedWithItsTypeAndRethrown()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Behavior<Change, Result>().Handle(new(), (_, _) => throw new InvalidOperationException(), Ct)
        );

        CollectedMeasurement<double> measurement = Single();
        Assert.Equal(typeof(InvalidOperationException).FullName, measurement.Tags[MetricConventions.TAG_ERROR_TYPE]);
        Assert.False(measurement.Tags.ContainsKey(MediatorMetrics.TAG_RESULT));
    }
}
