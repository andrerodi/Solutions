using System.Diagnostics;
using Ardalis.Result;
using Mediator;
using Microsoft.Extensions.Logging;

namespace AndRod.Solutions.Application.Behaviors;

/// <summary>
/// Logs every message with how it ended and how long it took, including validation and the transaction, and
/// records the same in <see cref="MediatorMetrics"/>.
/// </summary>
/// <remarks>
/// This behavior is registered right after <see cref="ActivityBehavior{TMessage, TResponse}"/>, so its logs carry
/// the message's trace, and it sees the outcome of the whole pipeline: a message rejected
/// by validation is logged with <see cref="ResultStatus.Invalid"/>, and an exception from any later step is logged
/// before it is rethrown.
/// </remarks>
/// <typeparam name="TMessage">The type of the message being handled.</typeparam>
/// <typeparam name="TResponse">The type of the response returned by the handler.</typeparam>
internal sealed class LoggingBehavior<TMessage, TResponse>(
    ILogger<LoggingBehavior<TMessage, TResponse>> logger,
    MediatorMetrics metrics
) : IPipelineBehavior<TMessage, TResponse>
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
        logger.LogDebug("Handling {MessageType}", MessageType);
        long started = Stopwatch.GetTimestamp();

        try
        {
            TResponse response = await next(message, cancellationToken);
            TimeSpan elapsed = Stopwatch.GetElapsedTime(started);
            metrics.RecordResponse(MessageType, Kind, elapsed, response);

            if (response is IResult { Status: var status } result && !MediatorMetrics.IsSuccess(status))
            {
                logger.LogWarning(
                    "Handled {MessageType} in {ElapsedMs:0.0} ms: {Status} {Errors}",
                    MessageType,
                    elapsed.TotalMilliseconds,
                    status,
                    Errors(result)
                );
            }
            else
            {
                logger.LogInformation(
                    "Handled {MessageType} in {ElapsedMs:0.0} ms",
                    MessageType,
                    elapsed.TotalMilliseconds
                );
            }

            return response;
        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
        {
            TimeSpan elapsed = Stopwatch.GetElapsedTime(started);
            metrics.RecordException(MessageType, Kind, elapsed, ex);
            logger.LogInformation(
                "Cancelled {MessageType} after {ElapsedMs:0.0} ms",
                MessageType,
                elapsed.TotalMilliseconds
            );
            throw;
        }
        catch (Exception ex)
        {
            TimeSpan elapsed = Stopwatch.GetElapsedTime(started);
            metrics.RecordException(MessageType, Kind, elapsed, ex);
            logger.LogError(
                ex,
                "Failed {MessageType} after {ElapsedMs:0.0} ms",
                MessageType,
                elapsed.TotalMilliseconds
            );
            throw;
        }
    }

    /// <summary>The errors of a failed result, validation errors included, but never the message itself.</summary>
    private static string[] Errors(IResult result) =>
        [.. result.Errors, .. result.ValidationErrors.Select(e => $"{e.Identifier}: {e.ErrorMessage}")];
}
