# S7comm-Plus Connector Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A read-only S7comm-Plus data source connector for S7-1200/1500 PLCs that polls each source at its own
poll interval over one shared connection per PLC, emits a `DataPoint` only on change (structures as one nested
value), and reports health against each source's max poll interval.

**Architecture:** New project `AndRod.Solutions.Infrastructure.S7Plus`. A thin `IS7PlusPlc` wraps the driver;
everything above it (change detection, structure values, read-health state machine, poll budget, scheduler) is
plain code tested without a PLC. One `S7PlusPoller` per PLC key is shared through `SharedSessionPool`, which moves
from the OPC UA project to Application. Domain/persistence/commands mirror the OPC UA ones.

**Tech Stack:** net10.0, `DotNetProjects.S7CommPlusDriver` 6.3.3, EF Core (SQLite in tests), Mediator,
Ardalis.Result, FluentValidation, Vogen, xunit.v3, NSubstitute, `Microsoft.Extensions.TimeProvider.Testing`.

**Spec:** `docs/superpowers/specs/2026-11-24-s7plus-connector-design.md`

## Global Constraints

- Driver: `DotNetProjects.S7CommPlusDriver` 6.3.3, LGPL-3.0-or-later. Separate DLL: no single-file publish, no IL
  merge, no AOT/trimming of it, no hash check. Add it to third-party notices with a link to its source.
- Client always `WriteEnabled = false`. Never call `SubscribeTagsAsync` (no PLC subscription attributes).
- `PollInterval`: 100 ms … 1 min, default 1 s. `MaxPollInterval`: ≥ `PollInterval`, ≤ 2 min, default 2 s.
- Reads chunked at **1,000 tags per `ReadAsync`**; passes never overlap; one connection per PLC key.
- PLC key = (host, security mode, user name, password). Port is always 102.
- A read timeout is a late read (affected leaves Bad for that read), never a connection loss. Driver
  `AutoReconnect` stays on. Only a non-transient failure ends subscriber streams.
- Read classification by refresh period R: on time `R ≤ P + ⅔(M − P)`; near `≤ M`; late `> M`.
- Health: Unhealthy after 3 late in a row; leave Unhealthy after 3 not-late in a row; Degraded until 10 on-time in
  a row after any near/late read. Not connected → Unhealthy. CPU not in RUN → Degraded.
- Save-time check: median of 3 reads of the union × 1.5 = worst pass; for every source on the PLC
  `PollInterval + worst pass ≤ MaxPollInterval`, else `Result.Invalid`. PLC unreachable → save with a warning.
- Program change: check the driver's structure hash after each (re)connect and every 30 s.
- The route keeps delivering data in every health state. Missing the max poll interval never lowers quality.
- Conventions: Ardalis.Result, FluentValidation, Vogen ids, `IAppDbContext` (no repositories), TPH discriminator
  `"S7Plus"`, DI via `TryAddEnumerable`, password as `Secret`, commands' `ToString()` omits the password.

## Review Focus

1. **A variable path that does not exist on the PLC** (typo, or removed by a TIA download): its `DataPoint` is
   Bad with `null` value and health names the path; the poller and the other variables keep running.
   → Task 7 `Subscribe_UnknownPath_EmitsBadAndKeepsOthers`.
2. **Two routes on the same data source**: one schedule, leaves read once per tick, both subscribers get initial
   values. → Task 7 `TwoSubscribers_SameSource_ReadOncePerTick_BothGetInitialValues`.
3. **Registrations added or removed while a pass is running**: no exception, change applies to the next pass.
   → Task 7 `Unsubscribe_DuringPass_DoesNotThrowAndStopsReadingItsLeaves`.
4. **More than 1,000 leaves with one chunk timing out**: only that chunk's leaves are Bad, the pass completes, the
   next pass reads them again. → Task 6 `ReadAsync_ChunkTimesOut_MarksOnlyThatChunkBad` (fake driver seam) and
   Task 7 `Pass_WithTimedOutLeaves_EmitsBadThenRecovers`.
5. **Array of structures in a selected structure** (`Steps[0]`, `Steps[1]`): value is a list of dictionaries,
   NaN that stays NaN is no change. → Task 4 `Build_ArrayOfStructures_IsListOfDictionaries`,
   Task 3 `AreEqual_NaNStaysNaN_IsEqual`.

---

## File Structure

```
src/AndRod.Solutions.Domain/DataSources/S7Plus/
  S7PlusSecurityMode.cs               enum Auto | Tls | LegacyChallenge
  S7PlusDataSourceConfiguration.cs    + validator
  S7PlusDataSource.cs                 + validator
  S7PlusDataSourceVariable.cs         + validator
src/AndRod.Solutions.Infrastructure/Persistence/Configurations/DataSources/*  add S7Plus discriminators/configs
src/AndRod.Solutions.Infrastructure/Persistence/Migrations/<ts>_AddS7PlusDataSources.cs
src/AndRod.Solutions.Application/Connections/SharedSessionPool.cs            moved from Infrastructure.OpcUa/Sessions
src/AndRod.Solutions.Application/DataSources/
  S7Plus/IS7PlusPollBudgetCheck.cs    interface + PollBudgetCheck record
  CreateS7PlusDataSource/  UpdateS7PlusDataSource/  GetS7PlusDataSource/  AddS7PlusDataSourceVariables/
  RemoveDataSourceVariable/*Handler.cs   made type-independent
  GetDataSources/GetDataSourcesQueryHandler.cs  "S7comm-Plus" kind + host address
src/AndRod.Solutions.Infrastructure.S7Plus/
  Values/LeafValue.cs                 snapshot + equality
  Values/S7PlusNode.cs                resolved tree of a variable
  Values/S7PlusStructureValue.cs      nested value + worst quality
  Health/ReadClass.cs, ReadHealthTracker.cs
  Polling/PollBudget.cs               pure save-time evaluation
  Polling/S7PlusPlcKey.cs
  Polling/S7PlusPoller.cs             scheduler, groups, fan-out, timing, program change
  Polling/S7PlusPollerPool.cs         SharedSessionPool<S7PlusPlcKey, S7PlusPoller>
  Plc/IS7PlusPlc.cs, Plc/DriverS7PlusPlc.cs, Plc/S7PlusConnectionLostException.cs
  S7PlusDataSourceConnector.cs, S7PlusDataSourceConnectorFactory.cs
  S7PlusPollBudgetCheck.cs            IS7PlusPollBudgetCheck implementation
  S7PlusMetrics.cs, DependencyInjection/DI.cs
test/AndRod.Solutions.Infrastructure.S7Plus.Tests/            unit tests (fake IS7PlusPlc, FakeTimeProvider)
test/AndRod.Solutions.Infrastructure.S7Plus.IntegrationTests/ real PLC, skipped when unreachable
```

---

### Task 1: Domain types

**Files:**
- Create: `src/AndRod.Solutions.Domain/DataSources/S7Plus/{S7PlusSecurityMode,S7PlusDataSourceConfiguration,S7PlusDataSource,S7PlusDataSourceVariable}.cs`
- Test: `test/AndRod.Solutions.Domain.Tests/VariableEndpoints/S7Plus/{S7PlusDataSourceConfigurationTests,S7PlusDataSourceTests,S7PlusDataSourceVariableTests}.cs`

**Interfaces:**
- Produces:
  - `enum S7PlusSecurityMode { Auto, Tls, LegacyChallenge }`
  - `S7PlusDataSourceConfiguration.Create(string host, S7PlusSecurityMode securityMode, string userName, Secret password, TimeSpan pollInterval, TimeSpan maxPollInterval)`; `Create()` defaults: `"localhost"`, `Auto`, `""`, `Secret.Empty`, 1 s, 2 s. Properties of the same names; `internal void Update(...)` same parameters.
  - Constants on the configuration: `MinPollInterval = 100 ms`, `MaxAllowedPollInterval = 1 min`, `MaxAllowedMaxPollInterval = 2 min`.
  - `S7PlusDataSource.Create(string name[, S7PlusDataSourceConfiguration])`, `AddVariableEndpoint(S7PlusDataSourceVariable)`, `RemoveVariableEndpoint(S7PlusDataSourceVariable)`, `Reconfigure(host, securityMode, userName, password, pollInterval, maxPollInterval)`, `IEnumerable<S7PlusDataSourceVariable> S7PlusVariableEndpoints`, `new S7PlusDataSourceConfiguration Configuration`.
  - `S7PlusDataSourceVariable.Create(string path, string? name = null)`; name defaults to `NameOf(path)` = last segment after the last `.` outside brackets (`dbD_Recipe.Recipe.Steps[0]` → `Steps[0]`).
  - Validators `S7PlusDataSourceConfigurationValidator`, `S7PlusDataSourceValidator` (internal, picked up by `AddValidatorsFromAssemblyContaining<DataSourceValidator>`), mirroring the OPC UA ones.

- [ ] **Step 1: Write failing tests** (copy the OPC UA test style)

```csharp
[Fact] public void Create_Default_HasSpecDefaults()
{   var c = S7PlusDataSourceConfiguration.Create();
    Assert.Equal(TimeSpan.FromSeconds(1), c.PollInterval);
    Assert.Equal(TimeSpan.FromSeconds(2), c.MaxPollInterval);
    Assert.Equal(S7PlusSecurityMode.Auto, c.SecurityMode); Assert.Same(Secret.Empty, c.Password); }

[Theory]
[InlineData(99, 2000, "Poll interval must be between 100 ms and 1 min.")]
[InlineData(60_001, 120_000, "Poll interval must be between 100 ms and 1 min.")]
[InlineData(1000, 999, "Max poll interval must not be shorter than the poll interval.")]
[InlineData(1000, 120_001, "Max poll interval must not exceed 2 min.")]
public void Validate_IntervalOutOfRange_ReportsError(int pollMs, int maxMs, string message) { /* resolve validator as ValidatorTests does; Assert.Contains message */ }

[Fact] public void Validate_EmptyHost_ReportsError()   // "Host is required."
[Fact] public void Validate_NonS7Variable_ReportsError() // mirrors the OPC UA "All VariableEndpoints must be of type" rule
[Theory][InlineData("dbD_Recipe.Recipe.Steps[0]", "Steps[0]")][InlineData("dbA.B", "B")][InlineData("dbA", "dbA")]
public void Create_WithoutName_UsesLastSegment(string path, string expected)
[Fact] public void AddVariableEndpoint_SamePathTwice_AddsOnce()
```

- [ ] **Step 2:** `dotnet test test/AndRod.Solutions.Domain.Tests --filter S7Plus` → FAIL (types missing).
- [ ] **Step 3:** Implement the four files as specified, mirroring `Domain/DataSources/OpcUa/*`.
- [ ] **Step 4:** Same command → PASS; whole `AndRod.Solutions.Domain.Tests` still passes.
- [ ] **Step 5:** Commit `feat(domain): add S7comm-Plus data source`.

### Task 2: Persistence

**Files:**
- Modify: `src/AndRod.Solutions.Infrastructure/Persistence/Configurations/DataSources/{DataSourceEntityConfiguration,DataSourceConfigurationEntityConfiguration,DataSourceVariableEntityConfiguration}.cs`
- Create: migration `AddS7PlusDataSources` (command in `MigrationTests` doc comment)
- Test: `test/AndRod.Solutions.Infrastructure.Tests/Persistence/DataSourcePersistenceTests.cs`, `SecretPersistenceTests.cs`

**Interfaces:** Consumes Task 1 types. Produces discriminator `"S7Plus"` on `SourceType`, `ConfigurationType`, `EndpointType`; `Host`, `SecurityMode` (stored as string), `UserName`, `Password` required; intervals stored as `TimeSpan`.

- [ ] **Step 1: Failing tests:** `S7PlusDataSource_RoundTrips` (save with 2 variables + all config values, reload in a fresh context, assert every property and both paths) and `S7PlusPassword_IsEncryptedAtRest` (same assertion as the OPC UA case in `SecretPersistenceTests`).
- [ ] **Step 2:** `dotnet test test/AndRod.Solutions.Infrastructure.Tests --filter "S7Plus|Migration"` → FAIL.
- [ ] **Step 3:** Add entity configurations (`S7PlusDataSourceEntityConfiguration` ignores `S7PlusVariableEndpoints`), then `dotnet dotnet-ef migrations add AddS7PlusDataSources --project src/AndRod.Solutions.Infrastructure --context AppDbContext --output-dir Persistence/Migrations`.
- [ ] **Step 4:** Same command → PASS including `Model_HasNoChangesWithoutAMigration`.
- [ ] **Step 5:** Commit `feat(persistence): store S7comm-Plus data sources`.

### Task 3: S7Plus project, shared pool move, leaf values

**Files:**
- Move: `src/AndRod.Solutions.Infrastructure.OpcUa/Sessions/SharedSessionPool.cs` → `src/AndRod.Solutions.Application/Connections/SharedSessionPool.cs` (namespace `AndRod.Solutions.Application.Connections`, `public`); its tests → `test/AndRod.Solutions.Application.Tests/Connections/SharedSessionPoolTests.cs`
- Create: `src/AndRod.Solutions.Infrastructure.S7Plus/AndRod.Solutions.Infrastructure.S7Plus.csproj` (like the OPC UA csproj: references Application; packages `DotNetProjects.S7CommPlusDriver` 6.3.3 with the LGPL comment from the browse tool, `Microsoft.Extensions.Diagnostics` 10.0.15; `InternalsVisibleTo` both S7Plus test projects), `Values/LeafValue.cs`
- Create: `test/AndRod.Solutions.Infrastructure.S7Plus.Tests/*.csproj` (like the OPC UA unit test csproj, plus `Microsoft.Extensions.TimeProvider.Testing` 10.11.1)
- Modify: `AndRod.Solutions.slnx` (add both projects)
- Test: `test/AndRod.Solutions.Infrastructure.S7Plus.Tests/Values/LeafValueTests.cs`

**Interfaces:**
- Produces: `internal sealed record LeafValue(bool IsSuccess, object? Value, string Status)` with `static LeafValue Ok(object? value)` (snapshots arrays via `Clone()`), `static LeafValue Bad(string status)`, `static bool AreEqual(LeafValue a, LeafValue b)` — same semantics as `LeafValue` in `tools/AndRod.Solutions.S7PlusBrowse/Program.cs`.

- [ ] **Step 1: Failing tests:** `AreEqual_SameScalar_True`, `AreEqual_ArraysElementwise_True`, `AreEqual_NaNStaysNaN_IsEqual`, `AreEqual_SameValueDifferentStatus_False`, `Ok_ClonesArray_LaterMutationNotVisible`.
- [ ] **Step 2:** `dotnet test test/AndRod.Solutions.Infrastructure.S7Plus.Tests` → FAIL.
- [ ] **Step 3:** Move the pool (update OPC UA usings), create projects, implement `LeafValue`.
- [ ] **Step 4:** `dotnet build AndRod.Solutions.slnx` succeeds; S7Plus, OPC UA and Application tests PASS.
- [ ] **Step 5:** Commit `feat(s7plus): add project and leaf values; share SharedSessionPool`.

### Task 4: Resolved tree and structure values

**Files:** Create `Values/S7PlusNode.cs`, `Values/S7PlusStructureValue.cs`; Test `Values/S7PlusStructureValueTests.cs`

**Interfaces:**
- Produces:
  - `internal enum S7PlusNodeKind { Leaf, Structure, ArrayOfStructures }`
  - `internal sealed record S7PlusNode(string Name, string SymbolPath, S7PlusNodeKind Kind, IReadOnlyList<S7PlusNode> Children)` with `IEnumerable<string> LeafPaths()` (depth first, in child order).
  - `internal static class S7PlusStructureValue { static (object? Value, DataQuality Quality) Build(S7PlusNode node, IReadOnlyDictionary<string, LeafValue> values); }` — Leaf → its value (null if not success); Structure → `Dictionary<string, object?>` (ordinal) by child `Name`; ArrayOfStructures → `List<object?>` in child order. Quality: Good if every leaf `IsSuccess`, else Bad (worst of leaves; there is no Uncertain source in S7).

- [ ] **Step 1: Failing tests:** `Build_Leaf_ReturnsValue`, `Build_Structure_IsNestedDictionary`, `Build_ArrayOfStructures_IsListOfDictionaries` (`Steps[0]`, `Steps[1]` each `{Temp, On}`), `Build_OneLeafBad_QualityBadAndValueNull`, `LeafPaths_DepthFirst`.
- [ ] **Step 2:** Run filter `S7PlusStructureValue` → FAIL. **Step 3:** Implement. **Step 4:** → PASS.
- [ ] **Step 5:** Commit `feat(s7plus): build structure values from leaves`.

### Task 5: Read health and poll budget (pure)

**Files:** Create `Health/ReadClass.cs`, `Health/ReadHealthTracker.cs`, `Polling/PollBudget.cs`; Test `Health/ReadHealthTrackerTests.cs`, `Polling/PollBudgetTests.cs`

**Interfaces:**
- Produces:
  - `internal enum ReadClass { OnTime, Near, Late }`; `static ReadClass ReadHealthTracker.Classify(TimeSpan refresh, TimeSpan poll, TimeSpan max)`.
  - `internal sealed class ReadHealthTracker(TimeSpan poll, TimeSpan max)`: `void Record(TimeSpan refreshPeriod, TimeSpan passDuration, int tagCount)`; `HealthStatus Status`; `IReadOnlyList<TimeSpan> LastRefreshPeriods` (≤ 10); `TimeSpan? LastPassDuration`; `int? LastTagCount`. Starts Healthy.
  - State machine (counts, not windows):
    ```
    lateStreak = c==Late ? lateStreak+1 : 0;  notLateStreak = c!=Late ? notLateStreak+1 : 0
    onTimeStreak = c==OnTime ? onTimeStreak+1 : 0
    if lateStreak >= 3: unhealthy = true
    if unhealthy && notLateStreak >= 3: unhealthy = false
    if c != OnTime: dirty = true
    if onTimeStreak >= 10: dirty = false
    Status = unhealthy ? Unhealthy : dirty ? Degraded : Healthy
    ```
  - `internal sealed record PollBudgetParticipant(string SourceName, TimeSpan PollInterval, TimeSpan MaxPollInterval, bool IsChangedSource)`;
    `static Result PollBudget.Evaluate(TimeSpan medianRead, int tagCount, IReadOnlyList<PollBudgetParticipant> participants)`: worst pass = median × 1.5; first participant (changed source first, then others by name) with `Poll + worstPass > Max` → `Result.Invalid(new ValidationError(message))`; needed max = `Poll + worstPass` rounded **up** to 50 ms. Messages exactly:
    - changed source: `"Reading {tagCount:N0} tags takes about {median} ms; with a poll interval of {poll} ms the max poll interval must be at least {needed} ms."`
    - another source: `"Would break '{SourceName}' (poll {poll} ms, max {max} ms): reading {tagCount:N0} tags takes about {median} ms."`
    (milliseconds as whole numbers, `CultureInfo.InvariantCulture`.)

- [ ] **Step 1: Failing tests:**
  - `Classify` theory with P=500, M=1000 (boundary 833.33 ms): 500→OnTime, 833→OnTime, 834→Near, 1000→Near, 1001→Late.
  - `ThreeLateInARow_Unhealthy`, `TwoLate_Degraded`, `Unhealthy_ThreeNotLate_Degraded`, `Degraded_TenOnTime_Healthy`, `Degraded_NineOnTimeThenNear_StaysDegraded`, `Near_Degraded`, `LastRefreshPeriods_KeepsTen`.
  - `Evaluate_Fits_Success` (median 100, P 500, M 1000), `Evaluate_OwnSourceTooTight_InvalidWithNeeded` (median 100, P 1000, M 1000 → needed 1150), `Evaluate_BreaksOther_NamesIt` (other "Press-01" P 500 M 1000, median 560 → message `"Would break 'Press-01' (poll 500 ms, max 1000 ms): reading 4,000 tags takes about 560 ms."`), `Evaluate_EqualPollAndMax_AlwaysInvalid`.
- [ ] **Step 2:** → FAIL. **Step 3:** Implement. **Step 4:** → PASS.
- [ ] **Step 5:** Commit `feat(s7plus): read health tracking and poll budget`.

### Task 6: PLC access seam and driver implementation

**Files:** Create `Plc/IS7PlusPlc.cs`, `Plc/S7PlusConnectionLostException.cs`, `Plc/DriverS7PlusPlc.cs`; Test `test/AndRod.Solutions.Infrastructure.S7Plus.IntegrationTests/` (new project, like the OPC UA integration csproj without the server package) `PlcTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  internal interface IS7PlusPlc : IAsyncDisposable
  {
      Task ConnectAsync(CancellationToken ct);
      /// Expanded tree for a symbol path, or null if the PLC has no such symbol.
      Task<S7PlusNode?> ResolveAsync(string symbolPath, CancellationToken ct);
      /// One value per path; chunked at 1,000 per driver ReadAsync. A chunk that times out → LeafValue.Bad("timeout") for its paths.
      /// Throws S7PlusConnectionLostException for a non-transient failure (S7CommPlusException.IsTransient == false, e.g. legitimation).
      Task<IReadOnlyDictionary<string, LeafValue>> ReadAsync(IReadOnlyCollection<string> leafPaths, CancellationToken ct);
      Task<string> GetProgramMarkerAsync(CancellationToken ct);   // ProgramChangeMarker.StructureHash
      Task InvalidateSymbolsAsync(CancellationToken ct);          // InvalidateSymbolCatalogAsync + clear browse cache
      Task<bool> IsRunningAsync(CancellationToken ct);            // OperatingState == Run
      Task<DataSourceBrowseResult> BrowseAsync(int maxNodes, CancellationToken ct);
      bool IsConnected { get; }
  }
  internal sealed class DriverS7PlusPlc(S7CommPlusClientOptions options, ILogger logger) : IS7PlusPlc
  ```
  Leaf rule as in the browse tool: `!IsStructure && (!HasChildren || IsArray)`; an array whose children are named `Name[i]` is `ArrayOfStructures`. Resolved `PlcTag`s are cached per path until `InvalidateSymbolsAsync`. Unknown paths in `ReadAsync` → `LeafValue.Bad("unknown symbol")`. Value conversion: start from `PlcTag.GetValue()`; strings stay `string`; record any type that needs mapping (DTL, WString, Char) in a `ValueConverter` with tests — follow what the browse tool shows for this PLC.
- Integration tests use env `S7PLUS_TEST_HOST` (default `192.168.2.150`) and skip (`Assert.Skip`) when port 102 is not reachable in 2 s.

- [ ] **Step 1: Failing integration tests:** `Resolve_Structure_HasLeaves` (`dbD_GlobalSettings`), `Resolve_Unknown_ReturnsNull`, `Read_1500Leaves_TwoChunksAllSuccess` (from `dbD_Recipe.Recipe`), `Read_UnknownPath_IsBad`, `ProgramMarker_IsStableAcrossCalls`, `IsRunning_True`, `Browse_ReturnsDataBlocks`.
- [ ] **Step 1b: Failing unit test** `ReadAsync_ChunkTimesOut_MarksOnlyThatChunkBad`: give `DriverS7PlusPlc` an internal constructor taking `Func<IReadOnlyList<string>, CancellationToken, Task<IReadOnlyDictionary<string, LeafValue>>> readChunk` and assert with 2,500 paths where chunk 2 throws `S7CommPlusTimeoutException`: chunks 1 and 3 values present, chunk 2 all `Bad("timeout")`.
- [ ] **Step 2:** Run both test projects → FAIL. **Step 3:** Implement. **Step 4:** → PASS against the PLC (and skip when unreachable).
- [ ] **Step 5:** Measure `GetProgramMarkerAsync` duration in `ProgramMarker_IsStableAcrossCalls` and write it to the test output; if > 200 ms, raise the period constant in Task 7 to 120 s and note it in the spec.
- [ ] **Step 6:** Commit `feat(s7plus): PLC access over S7CommPlusDriver`.

### Task 7: The poller

**Files:** Create `Polling/S7PlusPlcKey.cs`, `Polling/S7PlusPoller.cs`, `S7PlusMetrics.cs` (signatures listed in Task 8); Test `Polling/S7PlusPollerTests.cs` with `FakeS7PlusPlc` (in-memory tree + values, counts reads, can throw/timeout per path) and `FakeTimeProvider`

**Interfaces:**
- Consumes: `IS7PlusPlc`, `LeafValue`, `S7PlusNode`, `S7PlusStructureValue`, `ReadHealthTracker`.
- Produces:
  ```csharp
  internal sealed record S7PlusPlcKey(string Host, S7PlusSecurityMode SecurityMode, string UserName, string Password)
  { static S7PlusPlcKey From(S7PlusDataSourceConfiguration c); override ToString() => without password }

  internal sealed record PolledVariable(DataSourceVariable Variable);
  internal sealed record VariableUpdate(DataSourceVariable Variable, object? Value, DataQuality Quality,
                                        DateTimeOffset PassStarted, DateTimeOffset PassFinished);
  internal sealed record SourceTiming(HealthStatus Status, IReadOnlyList<TimeSpan> LastRefreshPeriods,
                                      TimeSpan? LastPassDuration, int? TagCount, IReadOnlyList<string> UnknownPaths);

  internal sealed class S7PlusPoller(IS7PlusPlc plc, TimeProvider time, S7PlusMetrics metrics, ILogger logger) : IAsyncDisposable
  {
      Task StartAsync(CancellationToken ct);              // connect, read marker, start loop
      /// Joins the group of source.Id (created if missing, settings replaced by the latest); reading
      /// the returned reader yields updates; disposing the subscription leaves the group.
      Task<PollSubscription> SubscribeAsync(S7PlusDataSource source, CancellationToken ct);
      SourceTiming? TimingOf(DataSourceId id);           // null if the source has no group
      IReadOnlyList<PollBudgetParticipant> Participants(DataSourceId changed);   // other groups
      IReadOnlySet<string> LeafPathsExcept(DataSourceId id);
      Task<bool> IsPlcRunningAsync(CancellationToken ct);
      bool IsBroken { get; }                              // non-transient failure; pool retires it
  }
  internal sealed class PollSubscription : IAsyncDisposable { ChannelReader<VariableUpdate> Updates { get; } }
  ```
- Behaviour (spec "S7PlusPoller"):
  - One group per `DataSourceId`; subscribers are reference-counted. Group schedule: `NextDue` starts at subscribe time; after a pass that read it, `NextDue += Poll` until `> now` (missed ticks skipped).
  - Loop: wait until min `NextDue` (`time.CreateTimer`/`Task.Delay(…, time)`); pass = union of leaf paths of due groups, read once via `plc.ReadAsync`; per due group record refresh period (finish − previous finish) in its `ReadHealthTracker`; per subscriber emit one `VariableUpdate` per variable whose leaves changed (by `LeafValue.AreEqual`) or whose quality changed; a new subscriber gets every variable on its first pass.
  - Unknown variable path (`ResolveAsync` null) → that variable emits once `Value = null, Quality = Bad` and appears in `UnknownPaths`; status ≥ Degraded while any exist.
  - Every 30 s and after each reconnect (driver `ConnectionStateChanged`): compare `GetProgramMarkerAsync`; on change `InvalidateSymbolsAsync`, re-resolve every group, reset last values so every variable emits again.
  - Connection down (transient): emit Bad once per variable, mark groups Unhealthy until the next successful pass. `S7PlusConnectionLostException`: complete every subscriber channel with the exception, set `IsBroken`.
  - Channels: `Channel.CreateBounded<VariableUpdate>(new BoundedChannelOptions(10_000) { FullMode = DropOldest })`.

- [ ] **Step 1: Failing tests:**
  - `Subscribe_FirstPass_EmitsEveryVariable`
  - `UnchangedValues_EmitNothing`; `OneLeafOfStructureChanges_EmitsWholeStructureOnce`
  - `TwoSources_ReadAtOwnIntervals` (500 ms and 60 s over 61 s fake time: 122 and 2 reads of their leaves; shared leaf read once when both due)
  - `TwoSubscribers_SameSource_ReadOncePerTick_BothGetInitialValues`
  - `SlowPass_SkipsMissedTicksNoBurst` (pass takes 1.3 × poll → one read per pass, refresh ≈ pass duration)
  - `Subscribe_UnknownPath_EmitsBadAndKeepsOthers`
  - `Pass_WithTimedOutLeaves_EmitsBadThenRecovers`
  - `Unsubscribe_DuringPass_DoesNotThrowAndStopsReadingItsLeaves`
  - `ProgramMarkerChanged_ReResolvesAndReemits`
  - `ConnectionLost_CompletesSubscribersWithError_IsBroken`
  - `TimingOf_ReflectsTracker` (3 late refreshes → `Unhealthy`)
- [ ] **Step 2:** → FAIL. **Step 3:** Implement. **Step 4:** → PASS (run 5× to catch timing flakiness: `for i in 1..5`).
- [ ] **Step 5:** Commit `feat(s7plus): shared poller with per-source schedules`.

### Task 8: Pool, connector, factory, metrics, DI

**Files:** Create `Polling/S7PlusPollerPool.cs`, `S7PlusDataSourceConnector.cs`, `S7PlusDataSourceConnectorFactory.cs`, `DependencyInjection/DI.cs`; Modify `src/AndRod.Solutions.Web/Program.cs` (+ Web csproj reference); Test `S7PlusDataSourceConnectorTests.cs`, `DependencyInjection/DITests.cs`, integration `ConnectorTests.cs`

**Interfaces:**
- Consumes: `S7PlusPoller`, `SharedSessionPool<S7PlusPlcKey, S7PlusPoller>` (`isOutdated: p => p.IsBroken`).
- Produces:
  - `public static IServiceCollection AddS7PlusInfrastructure(this IServiceCollection services)` — `AddMetrics`, `TryAddSingleton<S7PlusMetrics>`, `TryAddSingleton(TimeProvider.System)`, `TryAddSingleton<S7PlusPollerPool>`, `TryAddEnumerable(Singleton<IDataSourceConnectorFactory, S7PlusDataSourceConnectorFactory>)`, `TryAddSingleton<IS7PlusPollBudgetCheck, S7PlusPollBudgetCheck>` (Task 9 adds the class). Meter name `AndRod.Solutions.S7Plus`.
  - `S7PlusPollerPool.AcquireAsync(S7PlusDataSourceConfiguration, CancellationToken) → Lease` (creates `DriverS7PlusPlc` with `Address = host`, `SecurityMode`, `Username`, `Password`, `WriteEnabled = false`; logs key without password).
  - Connector (`IDataSourceConnector`):
    - `ConnectAsync` → lease; `Result.Unavailable(message)` on failure.
    - `SubscribeAsync` → `poller.SubscribeAsync(source)` and map each `VariableUpdate` to `DataPoint(SourceId, SourceName, Variable.Id, Variable.Name, Variable.Path, Value, PassStarted, PassFinished, Quality)`; stream ends (after reporting) when the channel completes.
    - `ReadAsync` → resolve + one `plc.ReadAsync` outside the schedule.
    - `BrowseAsync` → `plc.BrowseAsync(maxNodes: 20_000)`.
    - `CheckHealthAsync`: not connected → Unhealthy `"Not connected to PLC '{host}'."`; CPU not RUN → Degraded `"PLC '{host}' is not in RUN."`; else from `TimingOf(SourceId)`: null → Healthy `"Connected; no tags polled."`; Unhealthy description `"Values are read every {latest refresh:0.0} s; the max poll interval is {max:0.0} s ({tags:N0} tags, read takes {pass} ms)."`; Degraded description names near/late or unknown paths; `Data` = `pollIntervalMs`, `maxPollIntervalMs`, `lastRefreshPeriodsMs`, `lastPassMs`, `tagCount`.
  - Metrics (class created in Task 7, like `OpcUaMetrics`): `RecordPass(host, duration, tagCount)`, `RecordRefresh(sourceId, period, ReadClass)`, `RecordLateRead(sourceId)`, `RecordConnect(host, duration, Exception?)`.
  - `Program.cs`: `.AddS7PlusInfrastructure()` after `.AddOpcUaInfrastructure(...)`.
  - `GetDataSourcesQueryHandler`: `S7PlusDataSource => "S7comm-Plus"`, address `s7plus.Configuration.Host`.

- [ ] **Step 1: Failing tests:** `Factory_CanCreate_OnlyS7Plus`; `DI_RegistersFactoryOnce_WhenCalledTwice`; `Connector_MapsUpdateToDataPoint` (poller behind a fake plc); `CheckHealth_NoGroup_HealthyNoTags`; `CheckHealth_ThreeLate_UnhealthyWithMessage`; `CheckHealth_CpuStopped_Degraded`; `HealthConnector_SameKey_SharesPoller` (pool `LeaseCount == 2`). Integration: `Subscribe_RealPlc_FirstValuesArrive`, `CheckHealth_RealPlc_Healthy`.
- [ ] **Step 2:** → FAIL. **Step 3:** Implement. **Step 4:** unit + integration → PASS; `dotnet run --project src/AndRod.Solutions.Web` starts without DI errors.
- [ ] **Step 5:** Commit `feat(s7plus): connector, health and DI`.

### Task 9: Application commands and the save-time check

**Files:**
- Create: `Application/DataSources/S7Plus/IS7PlusPollBudgetCheck.cs`; `CreateS7PlusDataSource/`, `UpdateS7PlusDataSource/`, `GetS7PlusDataSource/`, `AddS7PlusDataSourceVariables/` (command + validator + handler each)
- Create: `src/AndRod.Solutions.Infrastructure.S7Plus/S7PlusPollBudgetCheck.cs`
- Modify: `Application/DataSources/RemoveDataSourceVariable/RemoveDataSourceVariableCommandHandler.cs` (load `DataSource`, remove by id for OPC UA and S7Plus); `Application/DataSources/AddDataSourceVariables/*` doc comment says "OPC UA" only
- Test: `test/AndRod.Solutions.Infrastructure.Tests/Setup/S7PlusDataSourceSetupTests.cs` (via `MediatorTestHost`, substitute `IS7PlusPollBudgetCheck`), `test/AndRod.Solutions.Infrastructure.S7Plus.Tests/S7PlusPollBudgetCheckTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public sealed record PollBudgetCheck(bool WasChecked, string? Warning);
  public interface IS7PlusPollBudgetCheck
  {   /// Invalid with the PollBudget message if a promise would break; success with WasChecked=false and
      /// Warning "The PLC could not be reached, so the poll intervals were not checked." when unreachable.
      Task<Result<PollBudgetCheck>> CheckAsync(S7PlusDataSource changed, CancellationToken ct); }

  CreateS7PlusDataSourceCommand(string Name, string Host, S7PlusSecurityMode SecurityMode, string? UserName, string? Password,
                                TimeSpan PollInterval, TimeSpan MaxPollInterval) : ICommand<Result<DataSourceId>>
  UpdateS7PlusDataSourceCommand(DataSourceId Id, long Version, string Name, string Host, S7PlusSecurityMode SecurityMode,
                                string? UserName, string? NewPassword, TimeSpan PollInterval, TimeSpan MaxPollInterval)
                                : ICommand<Result<PollBudgetCheck>>
  GetS7PlusDataSourceQuery(DataSourceId Id) : IQuery<Result<S7PlusDataSourceDetails>>
  S7PlusDataSourceDetails(DataSourceId Id, long Version, string Name, string Host, S7PlusSecurityMode SecurityMode,
                          string UserName, bool HasPassword, TimeSpan PollInterval, TimeSpan MaxPollInterval,
                          IReadOnlyList<DataSourceVariableDetails> Variables)
  AddS7PlusDataSourceVariablesCommand(DataSourceId Id, IReadOnlyCollection<NewDataSourceVariable> Variables)
                                : ICommand<Result<AddS7PlusVariablesOutcome>>
  AddS7PlusVariablesOutcome(int Added, string? Warning)
  ```
  - Handlers follow the OPC UA ones (name uniqueness via `SaveUniquelyNamedAsync`, `ExpectVersion`, empty new password keeps the stored one, `ToString()` without password). Update and Add call `CheckAsync` **after** changing the aggregate and **before** saving; Invalid → nothing saved. Update calls it only when intervals, host or credentials changed.
  - `S7PlusPollBudgetCheck`: acquire a pool lease for the changed source's key (time-limited to 10 s → unreachable warning); resolve the changed source's variables; union with `poller.LeafPathsExcept(changed.Id)`; read 3 times, median; `PollBudget.Evaluate(median, union.Count, [changed as IsChangedSource] + poller.Participants(changed.Id))`.

- [ ] **Step 1: Failing tests:** `Create_ThenGet_ReturnsDetailsWithoutPassword`; `Create_DuplicateName_Conflict`; `Update_StaleVersion_Conflict`; `Update_EmptyNewPassword_KeepsPassword`; `AddVariables_BudgetInvalid_NothingSaved`; `AddVariables_Unreachable_SavedWithWarning`; `RemoveVariable_S7Plus_Removes`; `GetDataSources_ListsS7PlusKindAndHost`; `CommandToString_OmitsPassword`. In S7Plus tests: `BudgetCheck_IncludesOtherGroupsLeavesAndParticipants` (fake plc counts paths read = own ∪ others).
- [ ] **Step 2:** → FAIL. **Step 3:** Implement. **Step 4:** whole solution `dotnet test AndRod.Solutions.slnx` → PASS (integration tests skip without PLC).
- [ ] **Step 5:** Commit `feat(s7plus): setup commands with save-time poll budget check`.

### Task 10: End-to-end on the real PLC and licensing

**Files:** Test `test/AndRod.Solutions.Infrastructure.S7Plus.IntegrationTests/RouteTests.cs`; Create/Modify the repo's third-party notices file (create `THIRD-PARTY-NOTICES.md` at the root if none exists)

- [ ] **Step 1: Failing integration test** `Route_LifeBitChanges_ArriveAsDataPoints`: S7 source with `dbD_GlobalSettings.LifeBit` and `dbD_GlobalSettings` (structure), P 100 ms, M 500 ms; subscribe through the connector for 5 s; assert ≥ 2 LifeBit points with alternating values, ≥ 1 structure point whose value is a `Dictionary<string, object?>` containing `"LifeBit"`, and `CheckHealthAsync` Healthy.
- [ ] **Step 2:** Run against the PLC → passes once Tasks 1–9 are in (if it fails, fix in the owning task's code).
- [ ] **Step 3:** Add the notices entry: package name and version, LGPL-3.0-or-later, source URL `https://github.com/dotnetprojects/S7CommPlusDriver`, and the note that the DLL is shipped unmodified and replaceable. Do the same for HarpoS7 (MIT) if it ships as a transitive dependency (`dotnet list package --include-transitive`).
- [ ] **Step 4:** `dotnet test AndRod.Solutions.slnx` → PASS.
- [ ] **Step 5:** Commit `test(s7plus): end-to-end against a real PLC; add license notices`.
