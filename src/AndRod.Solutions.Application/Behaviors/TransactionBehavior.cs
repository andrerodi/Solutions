using AndRod.Solutions.Application.Persistence;
using Ardalis.Result;
using Mediator;
using Microsoft.EntityFrameworkCore.Storage;

namespace AndRod.Solutions.Application.Behaviors;

/// <summary>
/// Runs every command in a database transaction: committed if the handler succeeds, rolled back if it returns a
/// failed Ardalis <see cref="Result"/> or throws. Queries do not get one; the source generator only adds this
/// behavior to messages that satisfy the <see cref="ICommand{TResponse}"/> constraint.
/// </summary>
/// <remarks>
/// Handlers still call <c>SaveAsync</c> themselves, which maps failed saves to results; EF Core wraps each save
/// in a savepoint, so a failed save leaves the transaction usable for the checks that explain the failure.
/// A command sent while a transaction is already open (e.g. from another handler) joins it.
/// </remarks>
internal sealed class TransactionBehavior<TCommand, TResponse>(IAppDbContext db)
    : IPipelineBehavior<TCommand, TResponse>
    where TCommand : notnull, ICommand<TResponse>
{
    public async ValueTask<TResponse> Handle(
        TCommand message,
        MessageHandlerDelegate<TCommand, TResponse> next,
        CancellationToken cancellationToken
    )
    {
        if (db.Database.CurrentTransaction is not null)
        {
            return await next(message, cancellationToken);
        }

        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        TResponse response = await next(message, cancellationToken);

        if (IsFailure(response))
        {
            // Not the request's token: a cancelled caller must not keep the transaction open.
            await transaction.RollbackAsync(CancellationToken.None);
        }
        else
        {
            await transaction.CommitAsync(cancellationToken);
        }

        // Disposing an uncommitted transaction (the handler threw) rolls it back.
        return response;
    }

    private static bool IsFailure(TResponse response) =>
        response is IResult { Status: not (ResultStatus.Ok or ResultStatus.Created or ResultStatus.NoContent) };
}
