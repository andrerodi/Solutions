using System.Collections.Concurrent;
using System.Data.Common;
using System.Reflection;
using AndRod.Solutions.Base.Domain.Entities;
using AndRod.Solutions.Base.Domain.Events;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AndRod.Solutions.Infrastructure.Persistence.Events;

/// <summary>
/// Hands the domain events raised on aggregates to their <see cref="INotificationHandler{TNotification}"/>s, only
/// once the changes are committed: when the transaction commits, or right after the save when no transaction is open.
/// Events of a failed or cancelled save, or of a transaction that is rolled back or never committed, are dropped.
/// </summary>
/// <remarks>
/// <para>
/// Every handler runs in a new DI scope of its own, so it gets its own DbContext and can save or send commands:
/// the request's context still has the just-committed transaction while this runs, and handlers sharing one
/// context would save each other's changes. Handlers therefore load what they need instead of reusing the
/// request's tracked entities.
/// </para>
/// <para>
/// One instance per DbContext (scoped), since it holds the events of that context's save and transaction.
/// A handler that throws is logged and does not stop the other handlers or events: the data is already committed.
/// </para>
/// </remarks>
internal sealed partial class DomainEventDispatchInterceptor(
    IServiceScopeFactory scopeFactory,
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
            Type handlerType = typeof(INotificationHandler<>).MakeGenericType(domainEvent.GetType());
            HandlerInvoker invoke = Invokers.GetOrAdd(domainEvent.GetType(), CreateInvoker);

            // Handler i runs in scope i; the first scope also tells how many handlers there are.
            int count = 1;
            for (int i = 0; i < count; i++)
            {
                await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
                object?[] handlers = [.. scope.ServiceProvider.GetServices(handlerType)];
                count = handlers.Length;
                if (i >= count)
                {
                    break;
                }

                try
                {
                    await invoke(handlers[i]!, domainEvent, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    LogHandlerFailed(ex, handlers[i]!.GetType().Name, domainEvent.GetType().Name, domainEvent.EventId);
                }
            }
        }
    }

    private delegate ValueTask HandlerInvoker(object handler, IDomainEvent domainEvent, CancellationToken ct);

    private static readonly ConcurrentDictionary<Type, HandlerInvoker> Invokers = new();

    private static readonly MethodInfo InvokeMethod = typeof(DomainEventDispatchInterceptor).GetMethod(
        nameof(Invoke),
        BindingFlags.NonPublic | BindingFlags.Static
    )!;

    private static HandlerInvoker CreateInvoker(Type eventType) =>
        InvokeMethod.MakeGenericMethod(eventType).CreateDelegate<HandlerInvoker>();

    private static ValueTask Invoke<TEvent>(object handler, IDomainEvent domainEvent, CancellationToken ct)
        where TEvent : IDomainEvent => ((INotificationHandler<TEvent>)handler).Handle((TEvent)domainEvent, ct);

    [LoggerMessage(Level = LogLevel.Error, Message = "Handler {Handler} of domain event {EventType} {EventId} failed")]
    private partial void LogHandlerFailed(Exception exception, string handler, string eventType, Guid eventId);
}
