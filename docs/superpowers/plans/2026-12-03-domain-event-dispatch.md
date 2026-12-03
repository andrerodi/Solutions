# Domain Event Dispatch Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Publish domain events raised on aggregates through Mediator's `IPublisher`, only after the data is committed.

**Architecture:** One scoped EF Core interceptor (`SaveChangesInterceptor` + `IDbTransactionInterceptor`) dequeues events
before each save, keeps them while the save/transaction is in flight, publishes them after commit (or right after the save
when no transaction is open) and drops them on failure/rollback. `IDomainEvent` becomes a Mediator `INotification`.

**Tech Stack:** .NET 10, EF Core 10 (SQLite), Mediator 3.0.2 (source generated), xUnit v3 on Microsoft.Testing.Platform,
NSubstitute, `Microsoft.Extensions.Diagnostics.Testing` (`FakeLogger`).

**Spec:** `docs/superpowers/specs/2026-12-03-domain-event-dispatch-design.md`

## Global Constraints

- `Mediator.Abstractions` version `3.0.2` (same as Application).
- Publish only after commit; never for a failed/cancelled save or rolled-back transaction.
- A throwing handler is logged and never rethrown; remaining events are still published.
- Events are published one at a time, in the order raised, as `Publish((object)evt)`.
- No repository/UoW wrappers; no outbox; no event consumers in this change.
- Format with CSharpier (`dotnet csharpier format .`) before each commit.

## Review Focus

1. **EF internal service provider churn** — a new interceptor instance per scope must not trigger EF's
   `ManyServiceProvidersCreatedWarning` (it throws by default after 20). Pinned by Task 2, `ManyScopes_DoNotThrow`.
2. **Handler saves from inside a handler** (re-entrancy on the same DbContext while publishing) — must not throw
   "collection modified" or re-publish the batch being published. Pinned by Task 1, `HandlerThatSaves_DoesNotRepublish`.
3. **Failed save followed by a successful one** in the same transaction (savepoint path in `TransactionBehavior`) — events
   of the failed save must not leak into the later commit. Pinned by Task 1, `FailedSave_EventsNotPublishedByLaterCommit`.
4. **Deleted aggregate** — its entry is detached after the save, so events must be taken before. Pinned by Task 1,
   `DeletedAggregate_EventsStillPublished`.
5. **Infrastructure resolved without Application** (existing `DITests`) — now needs an `IPublisher`; the DI doc comment
   must say so. Pinned by Task 2 updating `DITests`.

---

### Task 1: Dispatch interceptor (with Base/Domain changes it needs)

**Files:**
- Modify: `src/AndRod.Solutions.Base/AndRod.Solutions.Base.csproj` — add `<PackageReference Include="Mediator.Abstractions" Version="3.0.2" />`
- Modify: `src/AndRod.Solutions.Base/Domain/Events/DomainEvent.cs` — `public interface IDomainEvent : INotification` (`using Mediator;`)
- Modify: `src/AndRod.Solutions.Domain/DataSources/DataSource.cs:153-159` — both event records `internal` → `public`
- Modify: `src/AndRod.Solutions.Domain/Routes/Route.cs:162-173` — three event records `internal` → `public`
- Create: `src/AndRod.Solutions.Infrastructure/Persistence/Events/DomainEventDispatchInterceptor.cs`
- Test: `test/AndRod.Solutions.Infrastructure.Tests/Persistence/DomainEventDispatchTests.cs`

**Interfaces:**
- Produces: `internal sealed class DomainEventDispatchInterceptor(IPublisher publisher, ILogger<DomainEventDispatchInterceptor> logger) : SaveChangesInterceptor, IDbTransactionInterceptor`
  in namespace `AndRod.Solutions.Infrastructure.Persistence.Events`.

Test setup: per test, `SqliteDb _db = new()`; a recording publisher
`Substitute.For<IPublisher>()` whose `Publish(Arg.Any<object>(), Arg.Any<CancellationToken>())` appends the notification to
`List<object> _published` (and can be configured to throw for a given event); `FakeLogger<DomainEventDispatchInterceptor>`;
context via `_db.CreateContext(new DomainEventDispatchInterceptor(_publisher, _logger))`. Seed an `OpcUaDataSource` the way
`AggregateVersionTests` does (seeding context **without** the interceptor). Raise events with
`source.AddVariableEndpoint(OpcUaDataSourceVariable.Create(PATH))` → `DataSourceVariableAddedDomainEvent`.

- [ ] **Step 1: Write the failing tests** in `DomainEventDispatchTests`:
  - `Commit_PublishesAfterCommitNotBefore`: begin transaction, add variable, `SaveChangesAsync` → `Assert.Empty(_published)`;
    `CommitAsync` → single `DataSourceVariableAddedDomainEvent` with `SourceId == source.Id`.
  - `Rollback_PublishesNothing`: same up to save, then `RollbackAsync` → `Assert.Empty(_published)`; a later empty commit
    on a new transaction still publishes nothing.
  - `NoTransaction_PublishesRightAfterSave`: add variable, `SaveChangesAsync` → one event published.
  - `FailedSave_EventsNotPublishedByLaterCommit`: in a transaction, add variable, `db.ExpectVersion(source, 99)`,
    save throws `DbUpdateConcurrencyException`; clear the tracker, load again, add a different variable, save, commit →
    exactly one event, for the second variable's id.
  - `DeletedAggregate_EventsStillPublished`: remove the seeded variable, `db.Remove(source)`, save (no transaction) →
    one `DataSourceVariableRemovedDomainEvent`.
  - `OrderIsPreserved`: add PATH_2 then PATH_3 in one save → published variable ids in that order.
  - `ThrowingHandler_IsLoggedAndOthersStillPublished`: publisher throws `InvalidOperationException` for the first event;
    two events raised; commit succeeds, second event published, `_logger.Collector.GetSnapshot()` has one `LogLevel.Error`
    entry whose `Exception` is the thrown one.
  - `HandlerThatSaves_DoesNotRepublish`: publisher callback, on the first event only, adds another variable via the same
    context and calls `SaveChanges()` → `_published` ends with exactly 2 events (original, then the nested one).
  - `SyncSaveChanges_PublishesToo`: add variable, `db.SaveChanges()` (sync, no transaction) → one event.

- [ ] **Step 2: Run to verify they fail**

  Run: `dotnet test --project test/AndRod.Solutions.Infrastructure.Tests --filter-class "*DomainEventDispatchTests"`
  Expected: build error — `DomainEventDispatchInterceptor` not found.

- [ ] **Step 3: Make the Base/Domain changes** listed under Files.

- [ ] **Step 4: Implement `DomainEventDispatchInterceptor`**

  Fields: `List<IDomainEvent> _inFlight`, `List<IDomainEvent> _pending`. Hooks (override both sync and async variants):

  | Hook | Action |
  |---|---|
  | `SavingChanges` | `_inFlight.AddRange` of `DequeueDomainEvents()` for every `context.ChangeTracker.Entries<IAggregateRoot>()` |
  | `SavedChanges` | `context.Database.CurrentTransaction is null` → publish `_inFlight`; else move to `_pending` |
  | `SaveChangesFailed`, `SaveChangesCanceled` | clear `_inFlight` |
  | `TransactionCommitted` | publish `_pending` |
  | `TransactionRolledBack`, `TransactionFailed` | clear `_pending` |

  Publish helper: take the list into a local and replace the field with a new empty list **before** iterating (re-entrancy);
  for each event `await publisher.Publish((object)evt, cancellationToken)` inside `try/catch (Exception)` →
  `logger.LogError(ex, "Handling domain event {EventType} {EventId} failed", evt.GetType().Name, evt.EventId)`.
  Use `CancellationToken.None` in the commit/saved hooks (the data is committed; a cancelled caller must not skip events).
  Sync hooks call the async helper with `.AsTask().GetAwaiter().GetResult()`.
  Return values: pass through `result` / `eventData` unchanged, as `AggregateVersionInterceptor` does.

- [ ] **Step 5: Run to verify they pass**

  Run: same command as Step 2. Expected: all 9 PASS.

- [ ] **Step 6: Run the whole solution's tests** — `dotnet test` from the repo root. Expected: all pass (making events
  public must not break `Domain.Tests`).

- [ ] **Step 7: Format and commit**

  ```bash
  dotnet csharpier format .
  git add src/AndRod.Solutions.Base src/AndRod.Solutions.Domain src/AndRod.Solutions.Infrastructure test/AndRod.Solutions.Infrastructure.Tests
  git commit -m "feat(persistence): dispatch domain events after commit"
  ```

### Task 2: Register the interceptor in DI

**Files:**
- Modify: `src/AndRod.Solutions.Infrastructure/DependencyInjection/DI.cs` (`AddInfrastructure`, around line 52)
- Modify: `test/AndRod.Solutions.Infrastructure.Tests/DependencyInjection/DITests.cs`

**Interfaces:**
- Consumes: `DomainEventDispatchInterceptor(IPublisher, ILogger<DomainEventDispatchInterceptor>)` from Task 1.
- Produces: `AddInfrastructure` now requires an `IPublisher` registration (provided by `AddApplicationServices` in the Web host).

- [ ] **Step 1: Write the failing tests** in `DITests` (add a helper that builds the collection with
  `services.AddSingleton(Substitute.For<IPublisher>())` and use it in the existing resolve test too):
  - `AddInfrastructure_AddsDomainEventDispatchInterceptor`: in a scope, migrate, add an `OpcUaDataSource` with one variable,
    `SaveChanges()` → the substitute received one `Publish(Arg.Any<object>(), …)` call with a
    `DataSourceVariableAddedDomainEvent`.
  - `ManyScopes_DoNotThrow`: 30 iterations of create scope → resolve `AppDbContext` → `db.DataSources.Count()`; no exception
    (guards EF's `ManyServiceProvidersCreatedWarning`).

- [ ] **Step 2: Run to verify failure**

  Run: `dotnet test --project test/AndRod.Solutions.Infrastructure.Tests --filter-class "*DITests"`
  Expected: `AddInfrastructure_AddsDomainEventDispatchInterceptor` FAILS (no `Publish` received).

- [ ] **Step 3: Register it** in `AddInfrastructure`:
  `services.AddLogging();` `services.AddScoped<DomainEventDispatchInterceptor>();` and
  `services.AddDbContext<AppDbContext>((sp, o) => { configureDbContext(o); o.AddInterceptors(sp.GetRequiredService<DomainEventDispatchInterceptor>()); });`
  Extend the `<summary>` to say it dispatches domain events after commit and requires an `IPublisher`
  (e.g. from `AddApplicationServices`).

- [ ] **Step 4: Run to verify pass** — same command. Expected: all `DITests` PASS.

- [ ] **Step 5: Full check** — `dotnet build` and `dotnet test` from the repo root. Expected: build succeeds, all tests pass.
  Then start the Web app (`dotnet run --project src/AndRod.Solutions.Web`), add a variable to a data source on the Setup
  page, and confirm no errors in the log.

- [ ] **Step 6: Format and commit**

  ```bash
  dotnet csharpier format .
  git add src/AndRod.Solutions.Infrastructure test/AndRod.Solutions.Infrastructure.Tests
  git commit -m "feat(persistence): register domain event dispatcher"
  ```
