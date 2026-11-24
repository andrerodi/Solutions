# S7comm-Plus connector — design

Status: reviewed, awaiting approval · 2026-11-24

## Intent

Customers with Siemens S7-1200/1500 PLCs who do not want to (or cannot) enable OPC UA on the PLC should still be
able to route PLC data through AndRod.Solutions. The S7comm-Plus connector sits next to the OPC UA connector and
behaves the same way towards the rest of the system: it streams a `DataPoint` whenever a selected variable
changes, including whole structures.

The product runs on-prem at the customer, next to HMIs and SCADA systems we do not control. The connector must
never take PLC resources those systems depend on, and it must tell the operator plainly when the PLC cannot keep
up with what was configured.

## Goals

- Read selected PLC variables (atomic values, arrays, structures, arrays of structures) by symbol path.
- Behave like OPC UA monitored items: a `DataPoint` is emitted only when a value actually changed.
- Selecting a structure watches every leaf below it individually; a change of any leaf emits one `DataPoint` for
  the structure, with the whole structure as a nested value (same shape as `OpcUaObjectValue`).
- Two settings per data source (decided with the user):
  - **Poll interval** — how often the source's values are read.
  - **Max poll interval** — the promise the health check watches: "no value is older than this".
- Each source is read at its own poll interval, even when it shares the PLC with other sources.
- A selection that cannot keep its max poll interval is rejected when it is saved (if the PLC is reachable) and is
  reported through the health status at runtime.
- One poller per PLC, shared by every route and data source on that PLC, so the PLC is read once and the health
  status reflects the real total load.

## Non-goals

- Native S7 subscriptions (`SubscribeTagsAsync`). See "Why polling only".
- Writing to the PLC. The client is always created with `WriteEnabled = false`.
- Whole-DB block reads (5.5× faster in the spike, but see "Rejected for now").
- UI for creating/editing S7 data sources and browsing the PLC. Commands and queries are in scope; Blazor pages
  are a follow-up.
- Polling faster than configured to "use spare capacity".
- Multiple parallel connections or request pipelining per PLC (measured: no gain, the PLC is the bottleneck).

## Anti-goals (would be a failure even if it technically works)

- Using any of the PLC's subscription attributes (2,000 per PLC, shared across *all* connections, including the
  customer's HMI — verified on the test PLC).
- Stopping data delivery because the interval is missed. Late data is better than none.
- A health status that says "Healthy" while the configured interval is not met.

## Constraints

- Library: `DotNetProjects.S7CommPlusDriver` 6.3.3 (LGPL-3.0-or-later). Ship it as a separate, replaceable DLL:
  no single-file publish, no IL merging, no AOT/trimming of that assembly, no hash check of it. Third-party
  notices and a pointer to its source go with the product; the EULA must allow modification for debugging.
- Supported PLCs: S7-1200 FW ≥ 4.x and S7-1500, TIA projects with or without TLS (V17+ uses TLS; older uses the
  legacy challenge via HarpoS7). The driver's `S7CommPlusSecurityMode.Auto` picks the right one.
- One `ReadAsync` call runs under one `RequestTimeout` (default 5 s) regardless of how many tags it reads, so reads
  are chunked at **1,000 tags per call**.
- The PLC limits a single read request to 100 tags (`TagsPerReadRequest`); the driver splits internally.
- `DataSourceVariable.Path` is limited to 200 characters today. S7 symbol paths can be longer for deep
  structures; see "Left to the builder".
- Project conventions: Ardalis.Result, FluentValidation, Vogen ids, `IAppDbContext` without repositories, EF TPH
  with discriminators, DI via `TryAddEnumerable`, net10.0.

### Measured on the test PLC (S7-1513, FW 2.9, V17 project)

Single connection, 20 reads per size after one warm-up, scalar tags from one DB:

| tags | median | p95 |
|---:|---:|---:|
| 1 | 3.2 ms | 4.2 ms |
| 10 | 4.2 ms | 5.0 ms |
| 100 | 13.2 ms | 14.0 ms |
| 1,000 | 132.6 ms | 146.6 ms |
| 2,000 | 261.5 ms | 273.9 ms |
| 3,000 | 390.1 ms | 407.3 ms |

Roughly 3 ms + 0.13 ms per tag, linear, low spread (p95 5–10% above median). 35,242 tags: ~5.7 s. A 1200 or a
loaded CPU will be slower, which is why the limit is checked by measuring, never from the tag count.

## Why polling only

Native subscriptions consume the PLC-wide pool of 2,000 attributes shared with every other client. We cannot
know how many slots a customer's HMI uses or how it reacts when the pool is exhausted. Subscriptions also do not
catch more changes than polling (the PLC samples at the cycle time without queueing). Subscriptions can be added
later as an opt-in source behind the same change-detection layer; nothing in this design blocks that.

## Approaches considered

1. **One shared poller per PLC (chosen).** All routes and data sources pointing at the same PLC register their
   tags with one poller, which reads each source's tags at that source's poll interval over one connection, and
   records the timing of every read. `CheckHealthAsync` reports from those records, the same way the
   OPC UA connector reports from its shared session. *Pro:* the PLC is read once, health reflects real total load,
   and the save-time check can include tags already being polled. *Con:* registrations change while the poller
   runs; sources with different intervals must be scheduled on one connection.
2. **One poller per route plus a central timing store.** Simpler, closer to the OPC UA connector shape, but two
   routes on one PLC read it twice and each sees only its own share of the load, so an overloaded PLC can look
   healthy in every route.
3. **Health check measures a full read itself.** Rejected: extra PLC load for a snapshot only.

The user picked approach 1.

## Design

### Domain (`AndRod.Solutions.Domain/DataSources/S7Plus`)

Mirror the OPC UA types:

- `S7PlusDataSource : DataSource` with `Create(name[, configuration])`, `AddVariableEndpoint`,
  `RemoveVariableEndpoint`, `Reconfigure(...)`, and a validator that requires all variables to be
  `S7PlusDataSourceVariable`.
- `S7PlusDataSourceConfiguration : DataSourceConfiguration`
  - `Host` (string: IP or host name; port is always 102)
  - `SecurityMode` (Auto | Tls | LegacyChallenge; default Auto)
  - `UserName` (string, empty = none; only used by PLCs with user management)
  - `Password` (`Secret`, `Secret.Empty` = none; the PLC access-level password)
  - `PollInterval` (`TimeSpan`, default 1 s, allowed 100 ms … 1 min): how often the values are read.
  - `MaxPollInterval` (`TimeSpan`, default 2 s, allowed `PollInterval` … 2 min): the longest acceptable time between
    two reads of a value; what health checks against. The upper bound is above 1 min so that a 1-min poll interval
    still has room for the read itself (see "Save-time check").
- `S7PlusDataSourceVariable : DataSourceVariable`
  - `Path` = symbol path as the driver uses it: `DB.Member.Sub`, array elements as `Name[3]`,
    e.g. `dbD_Recipe.Recipe.Steps[0].Temperature`. A path may name a leaf, a structure, an array, or a whole DB.
  - `Name` defaults to the last path segment.

### Persistence

TPH discriminator value `"S7Plus"` on `DataSource` (`SourceType`), `DataSourceConfiguration`
(`ConfigurationType`) and `DataSourceVariable` (`EndpointType`), with entity configurations like the OPC UA ones
(password stored via the existing `Secret` encryption). A new EF migration. Required because routes and the
health checker load data sources from the database.

### Application

- `CreateS7PlusDataSourceCommand`, `UpdateS7PlusDataSourceCommand`, `GetS7PlusDataSourceQuery`, analogous to
  the OPC UA ones.
- `AddDataSourceVariablesCommand` is OPC UA specific today (`OfType<OpcUaDataSource>`). Make it work for S7
  data sources too (either dispatch by source type or a separate `AddS7PlusDataSourceVariablesCommand`; builder's
  choice, following whatever keeps the handler simple).
- Delete/Get/Remove-variable commands are already generic.

### Infrastructure project `AndRod.Solutions.Infrastructure.S7Plus`

References the driver package. Contains:

#### `S7PlusConnectorFactory : IDataSourceConnectorFactory`

`CanCreate` → `source is S7PlusDataSource`. Registered with `TryAddEnumerable` like OPC UA.

#### `S7PlusPollerPool` (singleton)

Shares one `S7PlusPoller` per **PLC key** = (host, security mode, user name, password), the same idea as
`OpcUaSessionKey`. Reuse the generic `SharedSessionPool<TKey, TSession>` from the OPC UA project — move it to a
shared place (e.g. `AndRod.Solutions.Infrastructure`) rather than copying it. Lease semantics as there: first
acquire connects, last release disconnects, failed connects are not cached.

Different data sources with the same key share a poller. Different credentials to the same PLC get separate
pollers (and separate connections); they do not see each other's load. Acceptable: rare in practice.

#### `S7PlusPoller`

Owns one `S7CommPlusClient` (`WriteEnabled = false`) and the poll loop.

- **Registrations.** A connector that subscribes registers its variables (resolved to leaves) together with its
  data source's `PollInterval` and `MaxPollInterval`; disposing the registration removes them. Registration changes
  take effect at the next read; tags are resolved (`GetTagsBySymbolsAsync`) when registered, not each read.
- **Leaf resolution.** For each variable path, browse the node (`S7CommPlusSymbolBrowser.BrowseNodeAsync`). A leaf
  is used as-is. A structure, DB, or array of structures is expanded recursively to its leaves; the variable keeps
  the list of leaves plus the tree shape for building the nested value. Arrays of atomic types are one leaf
  (`PlcTag` returns the array). This is what `PrepareAsync` in `tools/AndRod.Solutions.S7PlusBrowse` does.
- **Scheduling: each registration at its own poll interval.** Each registration has a fixed-rate schedule (due every
  `PollInterval`, aligned to when it registered). The loop waits until the earliest due time, then reads, in one
  pass, the deduplicated union of the leaves of **all registrations that are due**. A leaf shared by several
  registrations is read once and its value goes to each of them; a registration that is not due gets nothing that
  pass, even if some of its leaves were read for another one. Example: 500 ms and 1 min on one PLC → the 1-min tags
  are added to every 120th pass only.
- **One read at a time.** Passes never overlap. Reads within a pass are chunked at 1,000 tags per `ReadAsync`, one
  after another. A registration that falls due while a pass is running is read in the next pass, which starts right
  after (no catch-up burst: a registration is read at most once per pass however late it is; missed ticks are
  skipped, not queued).
- **Timing record.** Per registration, for each of its reads: when the read completed, the **refresh period** (time
  since its previous completed read), the pass duration and tag count. Keep the last 10 reads for health (see "Health"). A source's refresh period is about its poll interval
  when nothing blocks it, and grows by up to one pass of other registrations when it has to wait.
- **Change detection.** Per leaf, keep the last value and item status. Equality: scalars by `Equals`, arrays
  element-wise, strings by value (see `LeafValue.AreEqual` in the tool). Store a snapshot (arrays cloned).
- **Fan-out.** After each pass, every registration that was due receives the leaves of *its* variables that changed. The
  first successful read after a registration counts every leaf as changed (initial values), like an OPC UA
  monitored item.
- **Slow reads are not connection loss.** A read that hits `RequestTimeout` counts as a late read; the affected
  leaves get Bad quality for that read and polling goes on. Tearing down routes on an overloaded PLC would stop data
  delivery, which is an anti-goal.
- **Connection loss.** The driver's `AutoReconnect` stays on and handles transient failures. While the connection is
  down, every leaf is reported once with Bad quality and health is Unhealthy. Only a non-transient failure (e.g. the
  login or access level is rejected) ends all registrations' streams, so `RouteRun` reconnects with its existing
  back-off, and retires the poller from the pool.
- **PLC program changed (TIA download).** Tags are resolved once, so a download could otherwise leave values Bad
  or, worse, read from the wrong place. The poller reads the driver's program-change marker
  (`GetPlcStructureXmlAsync` → `S7CommPlusProgramChangeMarker`, a structure hash) after every (re)connect and
  periodically (every 30 s). When it changes: `InvalidateSymbolCatalogAsync`, re-resolve every registration, reset
  change detection so changed values are emitted again. Paths that no longer exist get Bad quality and make health
  Degraded with a message naming them. The builder must measure what reading the marker costs on the test PLC and
  lengthen the period if it is expensive.

#### `S7PlusDataSourceConnector : IDataSourceConnector`

- `ConnectAsync` acquires a poller lease. Returns `Unavailable` when the PLC can't be reached or rejects the login.
- `SubscribeAsync` registers the source's variables and yields `DataPoint`s:
  - **Leaf variable:** one `DataPoint` per change.
  - **Structure variable:** one `DataPoint` per read in which ≥1 leaf below it changed. `Value` is the whole
    structure as a nested `Dictionary<string, object?>` (arrays of structs as lists), the same shape as
    `OpcUaObjectValue`.
  - `SourceTimestamp` = start of the read pass (the PLC gives no per-value timestamp). `ReceivedTimestamp` = when
    the pass finished.
  - `Quality`: item read OK → Good; item error → Bad (value `null`). A structure takes the worst quality of its
    leaves. A change of quality alone also emits a `DataPoint`.
  - A missed max poll interval does not change quality; it is a health matter (the timestamps already show the age).
- `ReadAsync`: one read of the source's variables, outside the poll cycle, returning one `DataPoint` each.
- `BrowseAsync`: the PLC's symbol tree (`BrowseAsync` flat list built into `DataSourceNode`s). DBs and structures
  are `Object`, leaves are `Variable`, every node selectable. Truncate and set `IsTruncated` above a node limit.
- `CheckHealthAsync`: see below.

### Health

**Each source is judged against its own settings** (decided with the user), using the refresh periods of its own
registration. Example: A polls every 500 ms with a max of 1 s, B polls every 5 s with a max of 10 s; B gets many tags
and its pass takes 1.2 s → A has to wait behind B's pass and goes past 1 s → A is Unhealthy, B is Healthy. A
connector created only for a health check is created from its `DataSource`, so it knows which settings to use and
which registration (same source id) to look at.

Health is judged from the poller's timing window, so a connector created only for the health check (as
`PartnerHealthChecker` does) joins the existing poller through the pool and sees the real figures without
registering tags.

| Status | Condition |
|---|---|
| Unhealthy | not connected / login rejected (as today) |
| Unhealthy | 3 **late** reads in a row: the promise is broken. Message names the measured refresh period, the max poll interval, the tag count and the pass duration, e.g. *"Values are read every 1.6 s; the max poll interval is 1 s (3,200 tags, read takes 640 ms)."* |
| Degraded | any of the last 10 reads was **late** or **near** |
| Degraded | CPU not in RUN (`GetCpuStateAsync`) |
| Healthy | otherwise; if nothing is polled yet, "connected, no tags polled" |

Each read of a registration is classified by its refresh period R:

- **on time:** R ≤ `PollInterval + ⅔ × (MaxPollInterval − PollInterval)`
- **near:** above that, but R ≤ `MaxPollInterval` (close to the limit)
- **late:** R > `MaxPollInterval`

Recovery (decided with the user; counts, not time windows, so it scales with the interval and does not flap):

| From | To | When |
|---|---|---|
| Unhealthy (late reads) | Degraded | 3 reads in a row that are not late |
| Degraded (late or near reads) | Healthy | 10 reads in a row on time |
| Unhealthy (no connection) | judged by reads again | first successful read after reconnecting |
| Degraded (CPU not in RUN) | judged by reads again | CPU reports RUN |

Example: poll 500 ms → Healthy about 5 s after the last bad read; poll 1 min → about 10 min. The status shown
changes at the next round of `PartnerHealthChecker`, not at the exact read.

The figures (latest and worst refresh period of the last 10 reads, poll interval, max poll interval, tag count, pass duration, misses in window) go into `HealthCheckResult.Data`.

The route keeps delivering data in every one of these states.

### Save-time check

When variables are added to an S7 data source or its `PollInterval` / `MaxPollInterval` is changed:

1. Resolve the source's variables to leaves and add the leaves the PLC's poller is already reading for other
   registrations (if one is running). This is the worst case: every registration due in the same pass, which
   happens at start and whenever the schedules line up.
2. Read that union 3 times; take the median; the **estimated worst pass** is median × 1.5.
3. For every source on that PLC, including this one, the worst refresh period is about
   `PollInterval + estimated worst pass`. If that exceeds the source's `MaxPollInterval` → `Result.Invalid`
   (decided with the user: a change to one source must not silently break another). The message states the tag
   count, the measured time, the smallest max poll interval that would fit (rounded up to 50 ms) and, if it is
   another source's promise that would break, that source's name, e.g. *"would break 'Press-01' (poll 500 ms, max
   1 s): reading 4,000 tags takes about 560 ms"*.
4. If the PLC cannot be reached, save anyway and return a warning that the check could not be done.

This check is advisory against a moment in time; the runtime health is the authority.

### Metrics

Like `OpcUaMetrics`: pass duration histogram, refresh-period histogram per source, late-read counter, polled-tag gauge, tagged with the PLC host.

## Rejected for now: whole-DB block read

Reading a whole DB as one blob was 5.5× faster in the spike but needs custom decoders (values are little-endian
in that blob), hits a padding bug in the driver for arrays of structures (stride 114 vs. 120), cannot see the
retain area, and depends on driver internals. Revisit if large selections become common; report the padding bug
upstream.

## Accepted risk

The user accepts that a customer can configure things badly (e.g. too many tags, or an HMI that loads the PLC
heavily). Beyond the save-time check and an honest health status, the connector does not try to prevent it.

## Calls made by me (not discussed explicitly)

- `PollInterval` range 100 ms … 1 min (set by the user), default 1 s. `MaxPollInterval` default 2 s, must be
  ≥ `PollInterval`, upper bound 2 min (mine, so a 1-min poll interval still has room for the read).
- Safety factor 1.5; "near" = more than ⅔ of the room between poll and max interval used; 3 late reads in a row
  for Unhealthy, 3 not-late reads to leave it. (10 on-time reads back to Healthy was decided with the user.)
- Worst refresh period estimated as `PollInterval + worst pass` (all registrations due at once). Consequence:
  `MaxPollInterval = PollInterval` can never pass the save-time check.
- Missed ticks are skipped, not queued; a registration is read at most once per pass.
- Pollers keyed by host + credentials; different credentials → separate pollers.
- Source timestamp = start of the read pass; structure quality = worst leaf; quality change alone emits a data point.
- Missing the max poll interval does not lower data quality.
- Save-time check uses the median of 3 reads.
- A read timeout counts as a late read, not a connection loss; the driver's auto-reconnect stays on.
- Program changes detected via the driver's structure hash every 30 s and after reconnects.

## Left to the builder

- Whether `AddDataSourceVariablesCommand` dispatches by type or a separate S7 command is added.
- Where `SharedSessionPool` moves to, and how the poller exposes registrations (channels vs. callbacks).
- The exact type mapping from `PlcTag.GetValue()` to .NET values (strings, DTL/date types, WString, Char) —
  follow what the browse tool prints and what the OPC UA connector emits for the same PLC types.
- Path length: raise the 200-character limit for S7 paths (or for all) if real projects need it.
- Integration tests against the real PLC (192.168.2.150), skipped when unreachable, like the OPC UA integration
  tests.
