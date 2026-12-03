using System.Data.Common;
using AndRod.Solutions.Base.Domain.Entities;
using AndRod.Solutions.Base.Domain.Events;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace AndRod.Solutions.Infrastructure.Persistence.Events;

/// <summary>
/// Publishes the domain events raised on aggregates through <see cref="IPublisher"/>, only once the changes are
/// committed: when the transaction commits, or right after the save when no transaction is open. Events of a failed
/// or cancelled save, or of a transaction that is rolled back or never committed, are dropped.
/// </summary>
/// <remarks>
/// One instance per DbContext (scoped), since it holds the events of that context's save and transaction.
/// A handler that throws is logged and does not stop the remaining events: the data is already committed.
/// </remarks>
internal sealed partial class DomainEventDispatchInterceptor(
    IPublisher publisher,
    ILogger<DomainEventDispatchInterceptor> logger
) : SaveChangesInterceptor, IDbTransactionInterceptor
{
    // Taken from the aggregates for the save in progress.
    private List<IDomainEvent> _inFlight = [];

    // Saved inside a transaction that has not committed yet.
    private List<IDomainEvent> _pending = [];

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        TakeEvents(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default
    )
    {
        TakeEvents(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        if (Saved(eventData.Context) is { } committed)
        {
            PublishAsync(committed).AsTask().GetAwaiter().GetResult();
        }

        return result;
    }

    public override async ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData,
        int result,
        CancellationToken cancellationToken = default
    )
    {
        if (Saved(eventData.Context) is { } committed)
        {
            await PublishAsync(committed);
        }

        return result;
    }

    public override void SaveChangesFailed(DbContextErrorEventData eventData) => _inFlight.Clear();

    public override Task SaveChangesFailedAsync(
        DbContextErrorEventData eventData,
        CancellationToken cancellationToken = default
    )
    {
        _inFlight.Clear();
        return Task.CompletedTask;
    }

    public override void SaveChangesCanceled(DbContextEventData eventData) => _inFlight.Clear();

    public override Task SaveChangesCanceledAsync(
        DbContextEventData eventData,
        CancellationToken cancellationToken = default
    )
    {
        _inFlight.Clear();
        return Task.CompletedTask;
    }

    // A transaction that is disposed without commit or rollback raises no event, so anything still pending when the
    // next one starts belongs to a transaction that never committed.
    public DbTransaction TransactionStarted(
        DbConnection connection,
        TransactionEndEventData eventData,
        DbTransaction result
    )
    {
        _pending.Clear();
        return result;
    }

    public ValueTask<DbTransaction> TransactionStartedAsync(
        DbConnection connection,
        TransactionEndEventData eventData,
        DbTransaction result,
        CancellationToken cancellationToken = default
    )
    {
        _pending.Clear();
        return ValueTask.FromResult(result);
    }

    public void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) =>
        PublishAsync(TakePending()).AsTask().GetAwaiter().GetResult();

    public async Task TransactionCommittedAsync(
        DbTransaction transaction,
        TransactionEndEventData eventData,
        CancellationToken cancellationToken = default
    ) => await PublishAsync(TakePending());

    public void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData) => _pending.Clear();

    public Task TransactionRolledBackAsync(
        DbTransaction transaction,
        TransactionEndEventData eventData,
        CancellationToken cancellationToken = default
    )
    {
        _pending.Clear();
        return Task.CompletedTask;
    }

    public void TransactionFailed(DbTransaction transaction, TransactionErrorEventData eventData) => _pending.Clear();

    public Task TransactionFailedAsync(
        DbTransaction transaction,
        TransactionErrorEventData eventData,
        CancellationToken cancellationToken = default
    )
    {
        _pending.Clear();
        return Task.CompletedTask;
    }

    // Before the save, since deleted aggregates are detached afterwards. Anything still in flight belongs to a save
    // that did not complete: EF does not report every failure, e.g. not a DbUpdateConcurrencyException.
    private void TakeEvents(DbContext? context)
    {
        _inFlight.Clear();

        if (context is null)
        {
            return;
        }

        foreach (IAggregateRoot aggregate in context.ChangeTracker.Entries<IAggregateRoot>().Select(e => e.Entity))
        {
            _inFlight.AddRange(aggregate.DequeueDomainEvents());
        }
    }

    // The events to publish now if the save committed by itself; otherwise they wait for the transaction.
    private List<IDomainEvent>? Saved(DbContext? context)
    {
        List<IDomainEvent> saved = _inFlight;
        _inFlight = [];

        if (context?.Database.CurrentTransaction is not null)
        {
            _pending.AddRange(saved);
            return null;
        }

        return saved;
    }

    private List<IDomainEvent> TakePending()
    {
        List<IDomainEvent> pending = _pending;
        _pending = [];
        return pending;
    }

    // The data is committed, so neither a cancelled caller nor a failing handler may skip the remaining events.
    private async ValueTask PublishAsync(List<IDomainEvent> events)
    {
        foreach (IDomainEvent domainEvent in events)
        {
            try
            {
                await publisher.Publish((object)domainEvent, CancellationToken.None);
            }
            catch (Exception ex)
            {
                LogHandlerFailed(ex, domainEvent.GetType().Name, domainEvent.EventId);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Handling domain event {EventType} {EventId} failed")]
    private partial void LogHandlerFailed(Exception exception, string eventType, Guid eventId);
}
