# Routes with several sources — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A route reads from one or more data sources. Each source keeps exactly one connection, and changing a route
never interrupts a source.

**Architecture:**
- **Domain:** `Route` gets a child collection `RouteSource`, which mirrors `RouteTarget`.
- **Runner:** instead of one run per route, there is one run per data source. Its target set is the distinct union of
  the targets of every route the source is in. When that set changes, targets are added or removed **inside** the
  running source run.
- **Web:** `/nodes` draws one line per source per route and uses a new 3-state route health rule.

**Tech Stack:** .NET 10, EF Core 10 (SQLite), Mediator, FluentValidation, Ardalis.Result, Vogen, xunit v3 on
Microsoft.Testing.Platform, Blazor Server + MudBlazor 9 + Z.Blazor.Diagrams 3.0.5.

**Spec:** `docs/superpowers/specs/2026-12-04-route-multi-source-design.md`

## Global Constraints

- A route has ≥ 1 source and ≥ 1 target. Duplicate ids are ignored, as `AddTarget` does today.
- One connection per data source, however many routes it is in.
- A value reaches a target once, even if two routes of the same source lead to it.
- Existing routes keep their one source through the migration.
- Only a change to the **source's own settings** (source `Version`) reconnects the source.
- Adding or removing a target starts or stops only that target's publisher.
- A change to a **target's own settings** (target `Version`) reconnects only that publisher.
- Renaming a route changes nothing at runtime.
- Route health:
  - **Healthy** when every source and target is healthy.
  - **Unhealthy** when all sources are unhealthy, or all targets are unhealthy.
  - **Unknown** (`null`) when nothing is known to be bad and something is unknown.
  - **Degraded** otherwise.
- Out of scope: saving node positions, live values on the lines, and per-binding settings.
- Running tests:
  - one class: `dotnet test --project <test project dir> --filter-class "*.<ClassName>"`;
  - everything: `dotnet test`.

## Review Focus

1. **A source in two routes that share a target.** It must have exactly one publisher for that target. → Task 2,
   `Group_TwoRoutesOfOneSourceSharingATarget_ListTheTargetOnce`.
2. **A route whose source or target was deleted between loads.** Only that route is skipped; the other routes of the
   same source keep running. → Task 2, `Group_RouteWithMissingTarget_IsSkippedButTheSourcesOtherRoutesStay`.
3. **Removing a target while values are buffered for it.** Its publisher stops and is disposed, the source keeps
   reading, and the other targets keep receiving. → Task 6, `Apply_RemovingATarget_StopsOnlyItsPublisher`.
4. **Removing a source from a route on `/nodes` when it is the route's last source.** No command is sent; a warning
   says to delete the route instead. → Task 5, browser check step.
5. **Migrating a database that has routes.** Each route ends up with exactly its old source, and no rows are lost.
   → Task 3, `Migrate_CopiesEachRoutesSourceIntoRouteSources`.

---

### Task 0: Branch and commit the starting point

The `/nodes` spike and the approved spec are uncommitted on `ci/code-coverage`.

- [ ] **Step 1:** `git switch -c feat/route-multi-source` (from the current HEAD, carrying the working tree).
- [ ] **Step 2:** Commit the spike and the docs:
  - `git add src/AndRod.Solutions.Web docs/superpowers`
  - `git commit -m "feat(web): add /nodes data flow board spike"`

  Docs and the spike may go in separate commits.

---

### Task 1: Domain — routes with several sources

**Files:**
- Create: `src/AndRod.Solutions.Domain/Routes/RouteSource.cs`
- Modify: `src/AndRod.Solutions.Domain/Routes/Route.cs`
- Test: `test/AndRod.Solutions.Domain.Tests/Routes/RouteTests.cs`

**Interfaces:**
- Produces:
  - `RouteSourceId`: a Vogen Guid struct, same shape as `RouteTargetId`.
  - `RouteSource : Entity<RouteSourceId>` with `DataSourceId SourceId { get; }` and an
    `internal static RouteSource Create(DataSourceId)`.
  - `Route.Sources : IReadOnlyCollection<RouteSource>`, backing field `_sources`.
  - `Route.Create(string name, IEnumerable<DataSourceId> sourceIds, IEnumerable<DataTargetId> targetIds)`.
  - `Route.SetSources(IEnumerable<DataSourceId>)`, `Route.AddSource(DataSourceId)`, `Route.RemoveSource(DataSourceId)`.
    These have the same semantics and event rules as `SetTargets`, `AddTarget` and `RemoveTarget`.
  - `RouteSourceAddedDomainEvent(RouteId RouteId, DataSourceId SourceId)` and
    `RouteSourceRemovedDomainEvent(RouteId RouteId, DataSourceId SourceId)`.
  - Removed: `Route.SourceId`, `ChangeSource`, `RouteSourceChangedDomainEvent`.
  - Validator: `RuleFor(x => x.Sources).NotEmpty().WithMessage("Route must have at least one source.")`, and
    `RuleForEach(x => x.Sources)` with a `RouteSourceValidator` (message `"Route source is required."`).

- [ ] **Step 1: Write the failing tests.**
  - In `RouteTests`, replace `ChangeSource_*` and update every `Route.Create(..., SourceId, ...)` call to
    `[SourceId]`.
  - Add:
    - `Create_SetsSources`: `Create("Line 1", [SourceA, SourceB], [TargetA])` → `route.Sources.Select(s => s.SourceId)`
      equals `[SourceA, SourceB]`, and every `s.Id.IsInitialized()`.
    - `Create_DuplicateSourceIds_AreAddedOnce` → `Assert.Single(route.Sources)`.
    - `Create_RaisesSourceAddedPerSource`: 2 sources and 1 target → 2 `RouteSourceAddedDomainEvent` and 1
      `RouteTargetAddedDomainEvent`.
    - `AddSource_New_AddsAndRaisesEvent` / `AddSource_Existing_DoesNothing` (no events after a dequeue).
    - `RemoveSource_Existing_RemovesAndRaisesEvent` / `RemoveSource_Unknown_DoesNothing`.
    - `SetSources_AddsMissingRemovesOthersKeepsIdentity`: from `[A, B]` to `[B, C]` → B keeps its `RouteSource.Id`;
      one Added (C) and one Removed (A) event.
    - `Validate_NoSources_IsInvalid`: `Create("Line 1", [], [TargetA])` → an error with the message
      `"Route must have at least one source."`.
    - `Validate_UninitializedSource_IsInvalid`: `Create("Line 1", [default], [TargetA])` → `"Route source is required."`.
- [ ] **Step 2: Run the tests to see them fail.**
  - Run `dotnet test --project test/AndRod.Solutions.Domain.Tests --filter-class "*.RouteTests"`.
  - Expected: a compile error (`Sources`/`AddSource` not defined).
- [ ] **Step 3: Implement** `RouteSource.cs` and the `Route` changes listed above. `RouteSource` is a copy of the
  `RouteTarget` shape. Update the class XML doc: "Sends everything read from its data sources to one or more data
  targets."
- [ ] **Step 4: Run the tests to see them pass.** Run the command from Step 2. Expected: all `RouteTests` pass.
- [ ] **Step 5: Commit.** `git commit -am "feat(domain): routes read from one or more data sources"` (also `git add`
  the new file). Application, Infrastructure and Web don't compile until Tasks 2, 3 and 5.

---

### Task 2: Application — commands, queries and grouping routes by source

**Files:**
- Modify:
  - `Application/Routes/CreateRoute/CreateRouteCommand.cs` and its handler
  - `Application/Routes/UpdateRoute/UpdateRouteCommand.cs` and its handler
  - `Application/Routes/GetRoute/GetRouteQuery.cs` and its handler
  - `Application/Routes/GetRoutes/GetRoutesQuery.cs` and its handler
  - `Application/Routes/RouteReferences.cs`
  - `Application/DataSources/DeleteDataSource/DeleteDataSourceCommandHandler.cs:25`
  - `Application/DataSources/GetDataSources/GetDataSourcesQueryHandler.cs:20-24`
- Replace `Application/Routes/Running/RouteDefinition.cs` with `SourceDefinition.cs`.
- Modify: `Application/Routes/Running/RouteRunner.cs`, `RouteRun.cs` (renamed to `SourceRun.cs`)
- Test: `test/AndRod.Solutions.Application.Tests/Routes/RouteRunnerTests.cs`, a new `SourceDefinitionTests.cs`
  next to it.

All paths are under `src/AndRod.Solutions.`.

**Interfaces:**
- Consumes: Task 1's `Route` API.
- Produces:
  - `CreateRouteCommand(string Name, IReadOnlyCollection<DataSourceId> SourceIds, IReadOnlyCollection<DataTargetId> TargetIds)`.
  - `UpdateRouteCommand(RouteId Id, long Version, string Name, IReadOnlyCollection<DataSourceId> SourceIds, IReadOnlyCollection<DataTargetId> TargetIds)`.
    - Both validators: `SourceIds` `NotEmpty` → `"Route must have at least one source."`.
    - Each source id initialized → `"Route source is required."`.
    - The update handler calls `route.SetSources(command.SourceIds)`.
  - `RouteDetails(RouteId Id, long Version, string Name, IReadOnlyList<DataSourceId> SourceIds, IReadOnlyList<DataTargetId> TargetIds)`.
  - `RouteSummary(RouteId Id, string Name, IReadOnlyList<RouteSourceSummary> Sources, IReadOnlyList<RouteTargetSummary> Targets)`
    and `RouteSourceSummary(DataSourceId Id, string Name)`. Both lists are ordered by name, ignoring case.
  - `RouteReferences.CheckExistAsync(db, IReadOnlyCollection<DataSourceId> sourceIds, IReadOnlyCollection<DataTargetId> targetIds, ct)`.
    - Reports each missing source as `"Data source '{id}' does not exist."` and each missing target as before.
    - Returns all of them in one `NotFound`.
  - `internal sealed record SourceDefinition(DataSource Source, IReadOnlyList<DataTarget> Targets, IReadOnlyList<string> RouteNames)`
    - `Targets`: distinct by id, ordered by id.
    - `RouteNames`: used only for logs.
  - `internal static IReadOnlyList<SourceDefinition> SourceDefinition.Group(IEnumerable<Route> routes, IReadOnlyDictionary<DataSourceId, DataSource> sources, IReadOnlyDictionary<DataTargetId, DataTarget> targets)`
    - Skips a route if any of its sources or targets is missing from the dictionaries.
    - A source that is in no remaining route gets no definition.
  - `RouteRunner`:
    - `Running` → `IReadOnlyCollection<SourceDefinition>`;
    - `ApplyAsync(IReadOnlyCollection<SourceDefinition>)`, keyed by `Source.Id`.

    In this task a run is still restarted whenever its definition changes. The revision is the source id and version
    plus the target ids and versions; route versions are **not** part of it. Task 6 makes target changes live.

- [ ] **Step 1: Write the failing tests.**
  - `SourceDefinitionTests` (pure, no runner):
    - `Group_TwoRoutesOfOneSourceSharingATarget_ListTheTargetOnce`:
      - Routes `R1 [S1] → [A]` and `R2 [S1] → [A, B]` give one definition for S1.
      - Its target ids are `{A, B}`, and `RouteNames` are `["R1", "R2"]`.
    - `Group_RouteWithTwoSources_GivesEachSourceTheRoutesTargets`: `R2 [S2, S3] → [A, B]` gives two definitions, both
      with targets `{A, B}`.
    - `Group_RouteWithMissingTarget_IsSkippedButTheSourcesOtherRoutesStay`:
      - `R1 [S1] → [A]` and `R2 [S1] → [Missing]`, with `Missing` left out of `targets`.
      - Result: S1 with targets `{A}` only.
    - `Group_SourceInNoRoute_HasNoDefinition`.
  - `RouteRunnerTests`:
    - Change the `Definition(...)` helper to `new SourceDefinition(_source, targets, ["Route 1"])`.
    - Rename `Apply_WithAChangedRoute_RestartsIt` to `Apply_WithChangedTargets_AppliesThem`, which only asserts that
      `_targetB` receives a pushed value. Task 6 tightens it.
    - Rename `Apply_WithoutTheRoute_*` to `Apply_WithoutTheSource_StopsItAndClosesItsConnections`.
- [ ] **Step 2: Run the tests to see them fail.**
  - Run `dotnet test --project test/AndRod.Solutions.Application.Tests --filter-class "*.SourceDefinitionTests"`.
  - Expected: a compile error.
- [ ] **Step 3: Implement** the interfaces above.
  - `RouteRunner.LoadAsync` collects the source ids from `routes.SelectMany(r => r.Sources)`, loads the
    dictionaries, and returns `SourceDefinition.Group(...)`.
  - The log messages in `SourceRun` say "Data source {SourceName} (routes {RouteNames})" instead of
    "Route {RouteName}".
  - `DeleteDataSourceCommandHandler`: `db.Routes.Where(r => r.Sources.Any(s => s.SourceId == command.Id))`.
  - `GetDataSourcesQueryHandler`: project `r.Sources` into (SourceId, Name) pairs and build the lookup from them.
- [ ] **Step 4: Run the tests to see them pass.**
  - Run `dotnet test --project test/AndRod.Solutions.Application.Tests`.
  - Expected: all tests pass.
- [ ] **Step 5: Commit.** `feat(app): route commands take several sources; runner runs once per data source`.

---

### Task 3: Persistence and migration

**Files:**
- Modify: `src/AndRod.Solutions.Infrastructure/Persistence/Configurations/Routes/RouteEntityConfiguration.cs`
- Create: the migration `AddRouteSources` under `src/AndRod.Solutions.Infrastructure/Persistence/Migrations/`
- Test:
  - `test/AndRod.Solutions.Infrastructure.Tests/Persistence/RoutePersistenceTests.cs`
  - `Persistence/MigrationTests.cs`
  - `Routes/CreateRouteCommandTests.cs`
  - `Setup/RouteSetupTests.cs`
  - `Setup/DataSourceSetupTests.cs`
  - `Setup/DataTargetSetupTests.cs`

**Interfaces:**
- Consumes: Task 1's `Route.Sources`, `RouteSource`; Task 2's commands and queries.
- Produces:
  - Table `RouteSources(Id, RouteId, SourceId)`:
    - unique index on (`RouteId`, `SourceId`);
    - FK to `DataSources` with `Restrict`;
    - cascade from `Routes`.
  - `Routes.SourceId` is dropped.
  - Configure it as `RouteTargetEntityConfiguration` configures targets: `HasMany(x => x.Sources)` with the field
    `_sources`, field access, and `AutoInclude`.

- [ ] **Step 1: Write the failing tests.**
  - Update the existing callers to the `[sourceId]` and `SourceIds` forms.
  - `RoutePersistenceTests`:
    - `Rehydration_PreservesIdsSourcesAndTargets`: 2 sources; ids and `SourceId`s round-trip.
    - `DuplicateSourceInRoute_IsRejectedByDatabase`:
      - Insert a second `RouteSources` row for the same (route, source) pair through raw SQL.
      - Expect `DbUpdateException` or `SqliteException`.
    - `DeletingSourceUsedAsSecondSource_IsRejectedByDatabase`.
    - `RemovingSource_BumpsRouteVersionOnly`, mirroring the existing target test.
  - `RouteSetupTests`:
    - `Update_ChangesNameSourcesAndTargets`: `[_line1]` → `[_line1, _line2]`; `GetRouteQuery` returns both.
    - `Update_NoSources_IsInvalid`.
    - `Update_UnknownSource_IsNotFound`.
  - `CreateRouteCommandTests`: `UnknownSources_ReturnsNotFoundNamingEach`, where 2 unknown sources give 2 messages.
  - `DataSourceSetupTests`:
    - `Delete_UsedAsSecondSourceOfRoute_IsConflictNamingTheRoute`.
    - `List_ShowsRoutesOfEverySource`, where a route with 2 sources is listed under both.
  - `MigrationTests.Migrate_CopiesEachRoutesSourceIntoRouteSources`:
    1. On a fresh in-memory connection, `GetService<IMigrator>().Migrate("20261123233620_AddS7PlusDataSources")`.
    2. Insert a data source, a data target, a route and a route target with raw SQL. Copy the column lists from
       that migration's snapshot.
    3. `Migrate()`.
    4. Load the route through `AppDbContext` and assert `route.Sources.Single().SourceId` equals the inserted source.
- [ ] **Step 2: Run the tests to see them fail.**
  - Run `dotnet test --project test/AndRod.Solutions.Infrastructure.Tests`.
  - Expected: `Model_HasNoChangesWithoutAMigration` fails, and the new tests fail.
- [ ] **Step 3: Configure and create the migration.**
  - Update `RouteEntityConfiguration` and add a `RouteSourceEntityConfiguration`.
  - Run `dotnet dotnet-ef migrations add AddRouteSources --project src/AndRod.Solutions.Infrastructure --context AppDbContext --output-dir Persistence/Migrations`.
  - In `Up`, after `CreateTable("RouteSources")` and **before** dropping `Routes.SourceId`, add
    `migrationBuilder.Sql("INSERT INTO RouteSources (Id, RouteId, SourceId) SELECT Id, Id, SourceId FROM Routes;");`.
    Reusing the route id as the row id is safe because each route has exactly one row at this point.
  - Write `Down` the other way: re-add the column and fill it with `UPDATE Routes SET SourceId = (SELECT SourceId FROM RouteSources WHERE RouteId = Routes.Id LIMIT 1)`.
    Check the scaffolded `Down` for the order of statements.
- [ ] **Step 4: Run the tests to see them pass.**
  - Run `dotnet test --project test/AndRod.Solutions.Infrastructure.Tests`.
  - Expected: all tests pass.
- [ ] **Step 5: Commit.** `feat(infra): store route sources in their own table`.

---

### Task 4: Route health rule

**Files:**
- Create: `src/AndRod.Solutions.Application/Health/RouteHealth.cs`
- Test: `test/AndRod.Solutions.Application.Tests/Health/RouteHealthTests.cs`

**Interfaces:**
- Produces:
  `public static HealthStatus? RouteHealth.Of(IReadOnlyCollection<HealthStatus?> sources, IReadOnlyCollection<HealthStatus?> targets)`.

  It implements the route health rule from Global Constraints, checked in this order:
  1. If all sources are `Unhealthy`, or all targets are `Unhealthy` → `Unhealthy`.
  2. Else if any status is `Unhealthy` or `Degraded` → `Degraded`.
  3. Else if any status is `null` → `null`.
  4. Else → `Healthy`.

- [ ] **Step 1: Write the failing tests.** A `[Theory]` named `Of_CombinesSourcesAndTargets` with these rows
  (S = sources, T = targets, H/D/U/? = healthy, degraded, unhealthy, unknown):

  | S | T | Result |
  |---|---|---|
  | [H] | [H, H] | Healthy |
  | [H, U] | [H] | Degraded |
  | [H] | [U, H] | Degraded |
  | [U, U] | [H] | Unhealthy |
  | [H] | [U] | Unhealthy |
  | [H] | [?] | null |
  | [D] | [?] | Degraded |
  | [U] | [?] | Unhealthy |
- [ ] **Step 2: Run the tests to see them fail.**
  - Run `dotnet test --project test/AndRod.Solutions.Application.Tests --filter-class "*.RouteHealthTests"`.
  - Expected: a compile error.
- [ ] **Step 3: Implement** `RouteHealth.Of`.
- [ ] **Step 4: Run the tests to see them pass.** Expected: 8 pass.
- [ ] **Step 5: Commit.** `feat(app): route health rule for routes with several sources`.

---

### Task 5: Web — dialog, Setup tab and `/nodes` board

**Files:**
- Modify:
  - `src/AndRod.Solutions.Web/Components/Setup/RouteDialog.razor`
  - `Components/Setup/RoutesTab.razor:27`
  - `Components/Nodes/FlowModels.cs`
  - `Components/Pages/Nodes.razor`

**Interfaces:**
- Consumes: Task 2's commands and queries, and Task 4's `RouteHealth.Of`.
- Produces: no new public API.

- [ ] **Step 1: `RouteDialog`.**
  - "From data sources" becomes `MudSelect T="Guid" MultiSelection` bound to `IReadOnlyCollection<Guid> _sourceIds`.
    Use Guids, not Vogen ids, per the existing comment.
  - The `[Parameter] DataSourceId? SourceId` stays as the preselection for a new route.
  - With a single existing source and no preselection, that source is preselected, as today.
  - Saving maps to `SourceIds`. With no source chosen, show the error `"Choose at least one data source to read from."`.
- [ ] **Step 2: `RoutesTab`.** Show one chip for each entry in `context.Sources`.
- [ ] **Step 3: `/nodes` board (`Nodes.razor`, `FlowModels.cs`).**
  - **Rebuild:** one `source.Out → route.In` link for each `route.Sources` entry. A route's row rank is the smallest
    rank among its sources.
  - **ConnectAsync, Source + Route:** `UpdateRouteAsync` with `SourceIds = [.. existing, source]`.
    - Message: `"{source} now feeds {route}."`
    - If the source is already in the route, show Info `"{source} already feeds {route}."` and send nothing.
  - **ShouldDeleteLink, on a source → route link:** remove that source.
    - If it's the last one, show Warning `"{route} needs at least one source — delete the route instead."` and send
      nothing.
    - Always return `false`, as today.
  - **ApplyHealth:**
    - Route node health: `RouteHealth.Of(sources, targets)`.
    - Its text:
      - Healthy → `"Values are flowing"`;
      - Degraded → `"Some sources or targets are not available"`;
      - Unhealthy → `"Nothing can flow"`;
      - null → `"Not checked yet"`.
    - Line health: a source → route line takes the source's health; a route → target line takes the **target's**
      health.
  - **Route node stat:** show `"{n} sources · {m} targets"` when there is more than one source.
- [ ] **Step 4: Build and run all tests.**
  - Run `dotnet build` and then `dotnet test`.
  - Expected: 0 errors, 0 warnings that are new on this branch, and all tests pass.
- [ ] **Step 5: Check in the browser.**
  - Launch the app with `dotnet run --project src/AndRod.Solutions.Web --launch-profile http`.
  - Use Playwright with the system Chromium against `http://localhost:5030/nodes`.
  - Verify:
    1. Drag a 2nd source onto a route → a snackbar appears and a second line is drawn into the route.
    2. Select and delete that line → it's gone.
    3. Delete the last source line → the warning appears and the line stays.
    4. Open the Setup page → the Routes tab shows source chips.
    5. Take dark and light screenshots and check that the browser console has no errors.
  - Stop the app by the PID from `ss -ltnp | grep ':5030'`.
- [ ] **Step 6: Commit.** `feat(web): routes with several sources on setup and /nodes`.

---

### Task 6: Runner — change targets without interrupting the source

**Files:**
- Modify: `src/AndRod.Solutions.Application/Routes/Running/SourceRun.cs`, `RouteRunner.cs`
- Test: `test/AndRod.Solutions.Application.Tests/Routes/RouteRunnerTests.cs`

**Interfaces:**
- Consumes: Task 2's `SourceDefinition`.
- Produces:
  - `SourceRun.SourceVersion` (the version the run started with).
  - `Task SourceRun.UpdateTargetsAsync(IReadOnlyList<DataTarget> targets)`:
    - starts an output for each new target id;
    - stops and disposes the outputs of removed ids;
    - restarts the output of a target whose `Version` differs.
  - Each output has its own `CancellationTokenSource` and its own publish task.
  - The reading loop reads the current outputs array through `Volatile.Read`, so values are never handed to a stopped
    output's buffer after `UpdateTargetsAsync` returns.
  - `RouteRunner.ApplyAsync`:
    - a source that is gone → stop it;
    - `Source.Version` differs → stop it and start it again;
    - otherwise → `UpdateTargetsAsync`. The run's `Definition` is updated as well, so route names in logs stay
      current.

- [ ] **Step 1: Write the failing tests.**
  - Add a helper `static void SetVersion(IAggregateRoot aggregate, long version)` that sets `AggregateRoot<>.Version`
    through reflection. Persistence normally owns it.
  - Tests:
    - `Apply_AddingATarget_KeepsTheSourceConnected`:
      - Start with `[_targetA]`, then apply `[_targetA, _targetB]`.
      - The first connector is not disposed and `_connectors` created no second one (`NextAsync` times out → use a
        `TryNext` helper).
      - A pushed value reaches B.
    - `Apply_RemovingATarget_StopsOnlyItsPublisher`:
      - Start with `[A, B]` and push a value, then apply `[A]`.
      - `For(_targetB).Disposed` is true and the connector is not disposed.
      - A value pushed next reaches A, and B's published count stays the same.
    - `Apply_ChangedTargetSettings_ReconnectsOnlyThatPublisher`: `SetVersion(_targetA, 2)`, apply → a new publisher
      for A is created and the connector is not disposed.
    - `Apply_ChangedSourceSettings_ReconnectsTheSource`: `SetVersion(_source, 2)`, apply → the first connector is
      disposed and a second one is created.
    - `Apply_ChangedRouteNamesOnly_ChangesNothing`: apply the same source and targets with
      `RouteNames = ["Renamed"]` → no connector and no publisher is disposed or created.
- [ ] **Step 2: Run the tests to see them fail.**
  - Run `dotnet test --project test/AndRod.Solutions.Application.Tests --filter-class "*.RouteRunnerTests"`.
  - Expected: the add, remove and target-settings tests fail, because Task 2 restarts the whole run.
- [ ] **Step 3: Implement** `UpdateTargetsAsync`, the per-output cancellation, and the 3-way branch in `ApplyAsync`.
  `StopAsync` stops the reading loop and every output.
- [ ] **Step 4: Run the tests to see them pass.**
  - Run `dotnet test --project test/AndRod.Solutions.Application.Tests`, then the full `dotnet test`.
  - Expected: all tests pass.
- [ ] **Step 5: Commit.** `feat(app): change a source's targets without reconnecting it`.
