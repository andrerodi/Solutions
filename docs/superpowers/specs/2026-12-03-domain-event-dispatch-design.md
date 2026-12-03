# Domain event dispatch — design

## Intent

Aggregates (`DataSource`, `Route`) already raise domain events via `AggregateRoot.RaiseDomainEvent`, but nothing
dequeues or publishes them. Add an in-process dispatcher so application handlers can react to them, and only to
changes that are actually committed.

## Goals

- Hand every domain event raised on a tracked aggregate to its `INotificationHandler<TEvent>`s, each handler in a
  DI scope of its own.
- Handlers may save and send commands (decided after the final review).
- Publish **only after the data is committed**: after `TransactionCommitted` when a transaction is open (the
  normal case — `TransactionBehavior` wraps every command), or right after `SavedChanges` when there is none.
- Never publish events of a failed/cancelled save or a rolled-back transaction.
- Implemented as an EF Core SaveChanges interceptor (the user's choice).

## Non-goals

- No outbox / durability across crashes between commit and publish.
- No consumers yet (e.g. `RouteRunner` reacting immediately instead of on `ReloadInterval`).
- The TODO in `DataSource.cs` about a "variable endpoint service" stays out of scope.

## Anti-goals

- Handlers observing uncommitted data, or side effects for changes that were rolled back.
- A handler failure turning an already-committed command into a failure.

## Approaches

- **A. One interceptor that also watches transactions (chosen).** `SaveChangesInterceptor` + `IDbTransactionInterceptor`
  in one class; all logic in Infrastructure, `TransactionBehavior` unchanged, works for saves outside commands too.
- B. Interceptor buffers, `TransactionBehavior` publishes after commit. Splits logic across layers; saves outside
  commands need a second path.
- C. Outbox table + background publisher. Durable, but needs a migration, Vogen-id serialization and polling delay;
  not worth it for in-process consumers that already recover by periodic reload.

## Design

### Base

- Add `Mediator.Abstractions` 3.0.2 (same version as Application).
- `IDomainEvent : INotification`. Lets the Mediator source generator discover events and handlers at compile time
  and dispatch `Publish(object)` by runtime type without reflection. Cost: Base knows one interface-only library.

### Domain

- Make the five event records `public`: `DataSourceVariableAddedDomainEvent`, `DataSourceVariableRemovedDomainEvent`,
  `RouteSourceChangedDomainEvent`, `RouteTargetAddedDomainEvent`, `RouteTargetRemovedDomainEvent`.

### Infrastructure — `DomainEventDispatchInterceptor`

`internal sealed class DomainEventDispatchInterceptor : SaveChangesInterceptor, IDbTransactionInterceptor`,
registered **scoped** (one per `AppDbContext`) and added via
`AddDbContext<AppDbContext>((sp, o) => { configureDbContext(o); o.AddInterceptors(sp.GetRequiredService<…>()); })`,
next to the existing `AggregateVersionInterceptor`.

State: `inFlight` (dequeued for the current save) and `pending` (saved, awaiting commit), both ordered lists.

| Hook | Action |
|------|--------|
| `SavingChanges[Async]` | Dequeue events from every tracked `IAggregateRoot` into `inFlight`. Done before the save because deleted aggregates are detached afterwards. |
| `SavedChanges[Async]` | Transaction open → move `inFlight` to `pending`. No transaction → publish `inFlight`. |
| `SaveChangesFailed[Async]`, `SaveChangesCanceled[Async]` | Clear `inFlight`. |
| `TransactionCommitted[Async]` | Publish `pending`. |
| `TransactionRolledBack[Async]`, `TransactionFailed[Async]` | Clear `pending`. |

Dispatching: events one by one in the order raised; for each event, every registered
`INotificationHandler<TEvent>` runs in a **new DI scope of its own** (resolved via `IServiceScopeFactory`, invoked
through a cached generic delegate, not `IPublisher`). Reasons:

- While `TransactionCommitted` runs, EF still has the committed transaction as current on the request's context,
  so a handler saving (or sending a command) through that context fails. A fresh scope has a fresh context.
- Handlers sharing one context would save each other's leftover changes.

So handlers load what they need rather than reuse the request's tracked entities. If a handler throws, log it (handler,
event type, `EventId`) and continue with the other handlers and events; never rethrow, the data is committed.

Found during implementation:

- EF does not call `SaveChangesFailed` for `DbUpdateConcurrencyException`, so every save first drops what is still
  in flight from an earlier, incomplete save.
- A transaction disposed without commit/rollback (what `TransactionBehavior` does when the handler throws) raises no
  event, so `TransactionStarted` drops anything still pending. The list is swapped out before publishing so a
handler that itself saves (and raises events) does not mutate the list being iterated.

Sync hooks (`SavedChanges`, `TransactionCommitted`) publish synchronously by blocking on the async publish; the app
only uses async saves, so this path exists for completeness.

## Tests (Infrastructure.Tests, SQLite)

- Events published after commit, not before (assert nothing published between `SaveChanges` and `Commit`).
- Nothing published on rollback.
- Nothing published on a failed save (e.g. concurrency conflict); events are not re-published by a later save.
- Save with no transaction publishes immediately.
- Events from a deleted aggregate are still published.
- One throwing handler does not stop the others; the commit still succeeds.

## Left to the builder

- Exact test doubles for `IPublisher` / handlers, log message wording, file placement under
  `Infrastructure/Persistence/`.
