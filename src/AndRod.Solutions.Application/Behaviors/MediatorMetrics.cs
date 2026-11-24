using System.Diagnostics;
using System.Diagnostics.Metrics;
using AndRod.Solutions.Base.Telemetry;
using Ardalis.Result;
using Mediator;

namespace AndRod.Solutions.Application.Behaviors;

/// <summary>
/// The metrics of the commands and queries sent through the mediator, under the meter <see cref="METER_NAME"/>.
/// Registered as a singleton; recorded by <see cref="LoggingBehavior{TMessage, TResponse}"/>.
/// </summary>
/// <remarks>
/// Tagged per message type, a fixed set of a few dozen values; never with anything from the message itself.
/// </remarks>
internal sealed class MediatorMetrics
{
    public const string METER_NAME = "AndRod.Solutions.Mediator";

    /// <summary>The message type, e.g. <c>UpdateRouteCommand</c>.</summary>
    public const string TAG_MESSAGE = "androd.mediator.message";

    /// <summary>What the message is: <see cref="KIND_COMMAND"/>, <see cref="KIND_QUERY"/> or <see cref="KIND_REQUEST"/>.</summary>
    public const string TAG_KIND = "androd.mediator.kind";

    /// <summary>The <see cref="ResultStatus"/> of an Ardalis result, e.g. <c>Ok</c> or <c>Conflict</c>.</summary>
    public const string TAG_RESULT = "androd.mediator.result";

    public const string KIND_COMMAND = "command";
    public const string KIND_QUERY = "query";
    public const string KIND_REQUEST = "request";

    private readonly Histogram<double> _duration;

    public MediatorMetrics(IMeterFactory meterFactory)
    {
        ArgumentNullException.ThrowIfNull(meterFactory);

        Meter meter = meterFactory.Create(METER_NAME);

        _duration = meter.CreateHistogram(
            "androd.mediator.message.duration",
            "s",
            "How long handling a command or query took, including validation and the transaction; failed results "
                + "and exceptions carry error.type.",
            tags: null,
            MetricConventions.DurationAdvice
        );
    }

    /// <summary>Records a message that returned <paramref name="response"/>.</summary>
    /// <remarks>
    /// A failed Ardalis result carries its status as <see cref="MetricConventions.TAG_ERROR_TYPE"/> too, so failures
    /// can be found with <c>error.type</c> alone, as in the other meters.
    /// </remarks>
    public void RecordResponse(string message, string kind, TimeSpan duration, object? response)
    {
        TagList tags = new() { { TAG_MESSAGE, message }, { TAG_KIND, kind } };

        if (response is IResult { Status: var status })
        {
            string name = status.ToString();
            tags.Add(TAG_RESULT, name);

            if (!IsSuccess(status))
            {
                tags.Add(MetricConventions.TAG_ERROR_TYPE, name);
            }
        }

        _duration.Record(duration.TotalSeconds, tags);
    }

    /// <summary>Records a message whose handling threw <paramref name="error"/>, cancellation included.</summary>
    public void RecordException(string message, string kind, TimeSpan duration, Exception error) =>
        _duration.Record(
            duration.TotalSeconds,
            new TagList
            {
                { TAG_MESSAGE, message },
                { TAG_KIND, kind },
                { MetricConventions.TAG_ERROR_TYPE, MetricConventions.ErrorType(error) },
            }
        );

    /// <summary>The <see cref="TAG_KIND"/> of a message type.</summary>
    public static string KindOf(Type messageType) =>
        messageType switch
        {
            var t when typeof(IBaseCommand).IsAssignableFrom(t) => KIND_COMMAND,
            var t when typeof(IBaseQuery).IsAssignableFrom(t) => KIND_QUERY,
            _ => KIND_REQUEST,
        };

    /// <summary>Whether <paramref name="status"/> is one of the statuses Ardalis counts as success.</summary>
    public static bool IsSuccess(ResultStatus status) =>
        status is ResultStatus.Ok or ResultStatus.Created or ResultStatus.NoContent;
}
