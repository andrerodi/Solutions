# Routes with several sources — design

## Intent

A route today reads from exactly **one** data source and sends to one or more data targets. The user has three sources
where sources 2 and 3 should go "the same way" (route 2 → MQTT and RabbitMQ). Today that needs two routes with the
same target list. Instead, a route becomes a **hub**: any number of sources plug into it, and it sends to its targets.

On the `/nodes` board the route node stays as that hub, so lines meet in one place instead of every source wiring
each target on its own (the user's reason for keeping routes: less clutter).

## Goals

- A route has **one or more sources** and **one or more targets**.
- Each data source is read through **one connection**, however many routes it is plugged into (S7 PLCs allow only
  a few connections).
- A value goes to each target **once**, even when two routes of the same source lead to the same target.
- Existing routes carry over unchanged: each keeps its one source.
- `/nodes`: dragging source → route **adds** that source (today it replaces it). Deleting a source → route line
  removes that source.

## Non-goals

- Saving node positions on the board.
- Live values or message rates on the lines.
- Replacing the Setup page with `/nodes` (both stay; compare later).
- Per-binding settings such as a topic per route target (`RouteTarget` keeps its slot for it).

## Anti-goals

- A source opening more than one connection because it is in several routes.
- Duplicate messages at a target that is reachable through two routes of the same source.
- Losing or silently changing an existing route during the migration.

## Approaches

- **A. Routes as hubs, several sources per route (chosen).** Matches how the user described the setup; one place
  to change the targets for a group of sources; the board keeps the hub nodes.
- B. Drop routes, draw direct source → target lines. Simplest model, but the user expects it to get cluttered with
  every source wiring each target itself.
- C. Keep one source per route, only change the drawing. No model change, but does not solve "sources 2 and 3
  share route 2" — the targets would still be listed twice.

## Design

### Domain (`Route`)

- `SourceId` becomes a collection of child entities `RouteSource` (mirrors `RouteTarget`: own id, `SourceId`).
- `Route.Create(name, sourceIds, targetIds)`; duplicates are ignored, as for targets.
- `ChangeSource` is replaced by `SetSources(ids)`, `AddSource(id)` and `RemoveSource(id)`.
- Validation: at least one source, at least one target.
- Events: `RouteSourceChangedDomainEvent` is replaced by `RouteSourceAddedDomainEvent` and
  `RouteSourceRemovedDomainEvent`, the same shape as the target events. Nothing consumes the old event today.

### Persistence

- A new table `RouteSources(Id, RouteId, SourceId)`:
  - unique index on (RouteId, SourceId);
  - `Restrict` on the data source (it can't be deleted while it is used);
  - cascade from the route.
- `Routes.SourceId` is dropped.
- The migration copies each route's `SourceId` into one `RouteSources` row **before** dropping the column. The ids
  are new Guid v7 values, generated in the migration SQL or in a data step; the plan settles which.

### Application

- `CreateRouteCommand` / `UpdateRouteCommand`: `SourceId` → `IReadOnlyCollection<DataSourceId> SourceIds`
  (not empty, all initialized).
- `RouteReferences.CheckExistAsync` checks every source and names each missing one, as it does for targets.
- `RouteDetails.SourceIds`, and `RouteSummary.Sources` (id + name), the same shape as `Targets`.
- The "used by routes" checks (`DeleteDataSourceCommandHandler`, `GetDataSourcesQueryHandler`) query
  `RouteSources`.

### Engine (`RouteRunner`)

- Runs **one run per data source** instead of one per route. A source's run reads the source once and sends to the
  **distinct union** of the targets of every route that source is in.
- A source that no route uses is not read.
- **Routes never interrupt a source.** On each reload the runner compares per part, not per run:

  | Change | Effect |
  |---|---|
  | The source's own settings (source version) | Only that source reconnects. |
  | A target added to the source's set | Start a publisher for it. The source connection stays open. |
  | A target removed from the set | Stop its publisher. The source stays connected. |
  | A target's own settings (target version) | Only that target's publisher reconnects. |
  | Route renamed, or anything else that does not change the target set | Nothing. |

- `RouteRun` becomes a source run with a **changeable set of outputs**. The reading loop hands each value to the
  current outputs, and outputs can be added or removed while it runs. The buffer and publish loop for each target
  stays as it is today. Logs name the source and the routes.

### Web

- `RouteDialog`: "From data sources" becomes a multi-select. A new route can be opened with sources and targets
  already filled in.
- Setup page, Routes tab: the source column lists all sources.
- `/nodes`:
  - one line from each source to each route it is in;
  - source → route drag adds the source;
  - deleting a source → route line removes that source. On the last source it warns "delete the route instead";
  - source → target drag still opens "New route", filled in;
  - route health:
    - 🟢 healthy: all its sources and targets are healthy;
    - 🔴 unhealthy: all sources are down, **or** all targets are down (nothing can flow);
    - 🟡 degraded: anything in between, i.e. something is down or degraded but data still flows;
    - unknown: health is unknown and nothing is known to be down.

    Each line keeps its own exact health: source → route takes the source's; route → target takes the target's.
  - row ordering puts a route under its first source.

### Tests

- Domain: add, remove and set sources; duplicates; validation (no sources).
- Persistence: round trip with several sources; a data source that is in use cannot be deleted; the migration keeps
  an existing route's source.
- Runner:
  - two routes sharing a source → one connection, each target gets a value once;
  - adding or removing a target keeps the source connection open, and only the affected publisher starts or stops;
  - changing a source's settings reconnects only that source; renaming a route changes nothing.
- Commands: create and update with several sources; a missing source is reported.

## Left to the builder

- Where the migration generates the `RouteSources` row ids.
- Exact names and shapes in the Web layer.
- How the runner's tests observe "one connection" (the existing fake connector provider can count them).
