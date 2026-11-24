using System.Diagnostics;
using AndRod.Solutions.Base.Telemetry;
using Ardalis.Result;
using Mediator;

namespace AndRod.Solutions.Application.Behaviors;

/// <summary>The activity source of the mediator's spans, <see cref="SOURCE_NAME"/>.</summary>
internal static class MediatorTracing
{
    public const string SOURCE_NAME = "AndRod.Solutions.Mediator";

    public static readonly ActivitySource Source = new(SOURCE_NAME);
}

/// <summary>
/// Wraps every message in a span named after its type, tagged like <see cref="MediatorMetrics"/>, under the activity
/// source <see cref="MediatorTracing.SOURCE_NAME"/>.
/// </summary>
/// <remarks>
/// Registered as the outermost behavior, so the logs of the other behaviors and the handler, and the spans they
/// start (database, HTTP), are children of this one. A failed Ardalis result or an exception marks the span as an
/// error. Without a listener (tracing off or not sampled) no span is created and the message just passes through.
/// </remarks>
/// <typeparam name="TMessage">The type of the message being handled.</typeparam>
/// <typeparam name="TResponse">The type of the response returned by the handler.</typeparam>
internal sealed class ActivityBehavior<TMessage, TResponse> : IPipelineBehavior<TMessage, TResponse>
    where TMessage : notnull, IMessage
{
    private static readonly string MessageType = typeof(TMessage).Name;
    private static readonly string Kind = MediatorMetrics.KindOf(typeof(TMessage));

    public async ValueTask<TResponse> Handle(
        TMessage message,
        MessageHandlerDelegate<TMessage, TResponse> next,
        CancellationToken cancellationToken
    )
    {
        using Activity? activity = MediatorTracing.Source.StartActivity(MessageType);

        if (activity is null)
        {
            return await next(message, cancellationToken);
        }

        activity.SetTag(MediatorMetrics.TAG_MESSAGE, MessageType);
        activity.SetTag(MediatorMetrics.TAG_KIND, Kind);

        try
        {
            TResponse response = await next(message, cancellationToken);

            if (response is IResult { Status: var status })
            {
                string name = status.ToString();
                activity.SetTag(MediatorMetrics.TAG_RESULT, name);

                if (!MediatorMetrics.IsSuccess(status))
                {
                    activity.SetTag(MetricConventions.TAG_ERROR_TYPE, name);
                    activity.SetStatus(ActivityStatusCode.Error, name);
                }
            }

            return response;
        }
        catch (Exception ex)
        {
            activity.SetTag(MetricConventions.TAG_ERROR_TYPE, MetricConventions.ErrorType(ex));
            activity.SetStatus(ActivityStatusCode.Error, ex.Message);
            activity.AddException(ex);
            throw;
        }
    }
}
