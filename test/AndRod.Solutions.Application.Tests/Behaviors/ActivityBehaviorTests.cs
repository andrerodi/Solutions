using System.Collections.Concurrent;
using System.Diagnostics;
using AndRod.Solutions.Application.Behaviors;
using AndRod.Solutions.Base.Telemetry;
using Ardalis.Result;
using Mediator;

namespace AndRod.Solutions.Application.Tests.Behaviors;

/// <summary>The spans <see cref="ActivityBehavior{TMessage, TResponse}"/> starts.</summary>
public sealed class ActivityBehaviorTests : IDisposable
{
    public sealed record Change : ICommand<Result>;

    public sealed record Find : IQuery<string>;

    private const string TEST_SOURCE_NAME = "AndRod.Solutions.Tests.ActivityBehavior";

    private static readonly ActivitySource TestSource = new(TEST_SOURCE_NAME);

    private readonly ConcurrentQueue<Activity> _stopped = new();
    private readonly ActivityListener _listener;

    // Every test runs under its own parent, so spans from tests running in parallel are told apart by trace id.
    private readonly Activity _parent;

    public ActivityBehaviorTests()
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is MediatorTracing.SOURCE_NAME or TEST_SOURCE_NAME,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = _stopped.Enqueue,
        };
        ActivitySource.AddActivityListener(_listener);
        _parent = TestSource.StartActivity("test")!;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _parent.Dispose();
        _listener.Dispose();
    }

    private Activity Single() =>
        Assert.Single(_stopped, a => a.Source.Name == MediatorTracing.SOURCE_NAME && a.TraceId == _parent.TraceId);

    [Fact]
    public async Task SuccessfulCommand_IsAChildSpanTaggedWithMessageKindAndResult()
    {
        await new ActivityBehavior<Change, Result>().Handle(new(), (_, _) => new(Result.Success()), Ct);

        Activity activity = Single();
        Assert.Equal(nameof(Change), activity.DisplayName);
        Assert.Equal(_parent.SpanId, activity.ParentSpanId);
        Assert.Equal(nameof(Change), activity.GetTagItem(MediatorMetrics.TAG_MESSAGE));
        Assert.Equal(MediatorMetrics.KIND_COMMAND, activity.GetTagItem(MediatorMetrics.TAG_KIND));
        Assert.Equal("Ok", activity.GetTagItem(MediatorMetrics.TAG_RESULT));
        Assert.Null(activity.GetTagItem(MetricConventions.TAG_ERROR_TYPE));
        Assert.Equal(ActivityStatusCode.Unset, activity.Status);
    }

    [Fact]
    public async Task HandlerRunsInsideTheSpan()
    {
        Activity? current = null;

        await new ActivityBehavior<Change, Result>().Handle(
            new(),
            (_, _) =>
            {
                current = Activity.Current;
                return new(Result.Success());
            },
            Ct
        );

        Assert.Same(Single(), current);
    }

    [Fact]
    public async Task FailedResult_MarksTheSpanAsError()
    {
        await new ActivityBehavior<Change, Result>().Handle(new(), (_, _) => new(Result.Conflict("taken")), Ct);

        Activity activity = Single();
        Assert.Equal("Conflict", activity.GetTagItem(MediatorMetrics.TAG_RESULT));
        Assert.Equal("Conflict", activity.GetTagItem(MetricConventions.TAG_ERROR_TYPE));
        Assert.Equal(ActivityStatusCode.Error, activity.Status);
    }

    [Fact]
    public async Task QueryWithoutResult_HasNoResultTag()
    {
        await new ActivityBehavior<Find, string>().Handle(new(), (_, _) => new("found"), Ct);

        Activity activity = Single();
        Assert.Equal(MediatorMetrics.KIND_QUERY, activity.GetTagItem(MediatorMetrics.TAG_KIND));
        Assert.Null(activity.GetTagItem(MediatorMetrics.TAG_RESULT));
        Assert.Equal(ActivityStatusCode.Unset, activity.Status);
    }

    [Fact]
    public async Task Exception_IsRecordedOnTheSpanAndRethrown()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await new ActivityBehavior<Change, Result>().Handle(
                new(),
                (_, _) => throw new InvalidOperationException("boom"),
                Ct
            )
        );

        Activity activity = Single();
        Assert.Equal(ActivityStatusCode.Error, activity.Status);
        Assert.Equal(typeof(InvalidOperationException).FullName, activity.GetTagItem(MetricConventions.TAG_ERROR_TYPE));
        Assert.Contains(activity.Events, e => e.Name == "exception");
    }
}
