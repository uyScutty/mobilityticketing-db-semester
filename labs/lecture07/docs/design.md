# Design decision

# Lecture 7 – Design Decision

## 1. Read Model Design Alternatives

### Design A – Direct Live Query (Chosen)

The Live Board reads directly from PostgreSQL using EF Core LINQ queries with projection to `RouteOverviewDto`.

The database filters scheduled trips within the requested UTC window and calculates the departure count and earliest departure for each route.

This design supports arbitrary time windows and returns current values without maintaining additional summary tables.

### Design B – Maintained Summary Table (Alternative)

A separate read-model table stores precomputed departure information.

The table must be updated whenever trips are cancelled, routes are renamed, or other relevant data changes. So when live queries are performed we need to guarantee that the data is up to date and therefore a Maintained Read model is not the right way to guarantee strong consitency.

This can reduce query computation but introduces additional storage, synchronization logic and the risk of stale data. 
A summary table could be a future addition - if the specific buisness rules would demand a more performance optimized approach and the workload of queries are known to be very heavy and how often data is expected to be updated.


## 2. Command and Query Paths

| Operation | Type | Database responsibility |
|---|---|---|
| ReadOverview | Query | Read Routes and Trips using projection |
| CancelTrip | Command | Lock and update Trip status |
| RenameRoute | Command | Update Route name |
| BookTrip | Command | Check existing request, lock Trip, validate status and insert Booking |
| PublishSnapshot | Command | Read current overview and persist immutable snapshot |
| ReadSnapshot | Query | Read saved snapshot without loading Route or Trip entities |

## 3. Transaction Boundaries

**Booking:** Begin transaction → check existing request → lock Trip → validate current status → insert Booking and receipt → commit.

**Publication:** Begin transaction → check existing plan ID → calculate the current overview → save snapshot header and rows → commit.

Published snapshots must remain unchanged after cancellations or route renames.

The `DatabaseSession.WriteAsync` and `LockTripAsync` helpers coordinate writes and protect booking against concurrent cancellations.

```text
ReadOverviewAsync(window)
  -> LiveRouteOverviewQuery
  -> lab07.routes + lab07.trips
  -> SQL projection: route name, COUNT(Scheduled trips), MIN(departure)
  -> RouteOverviewDto[]

CancelTripAsync(tripId)
  -> CancelTripCommand
  -> [transaction + trip row lock]
  -> lab07.trips.status = 'Cancelled' (row retained)

RenameRouteAsync(routeId, name)
  -> RenameRouteCommand
  -> [transaction]
  -> lab07.routes.short_name = trimmed name

BookTripAsync(tripId, requestId)
  -> BookTripCommand
  -> [transaction + request-ID advisory lock + trip row lock]
  -> check existing lab07.bookings request_id first
  -> check current lab07.trips.status, insert lab07.bookings receipt

PublishSnapshotAsync(snapshotId, window)
  -> PublishSnapshotCommand
  -> [transaction + snapshot-ID advisory lock]
  -> check existing lab07.published_plans ID/window
  -> read current lab07.routes + lab07.trips overview
  -> insert lab07.published_plans + lab07.published_plan_rows
  -> SaveChanges -> BeforePublishCommit hook -> COMMIT

ReadSnapshotAsync(snapshotId)
  -> ReadSnapshotQuery
  -> one projected LEFT JOIN of lab07.published_plans and
     lab07.published_plan_rows
  -> PublishedSnapshot with RouteOverviewDto[]
```


Alternatives and decision (approximately 150 words)
Option A – Direct live projection (chosen): For each board request, query routes and use SQL COUNT and MIN over scheduled trips in the supplied UTC window. The LINQ projection returns only the displayed values, including routes with no matching departures; no Route or Trip entities are materialized. A cancellation updates the authoritative trips.status, and a rename updates routes.short_name; the next successful board query sees the committed values. The design is simple and supports arbitrary valid time windows, at the cost of recalculating aggregates for each request.

Option B – Maintained summary table: Persist counts and next departures per route/window. Reads could be cheaper under high traffic, but every cancellation and schedule change would need coordinated summary updates. Arbitrary windows, invalidation and finding a replacement earliest departure make this considerably more complex. We therefore choose direct projection. Published plans are a separate, intentionally immutable read model: publication copies the route name, count, next departure, time window and timestamp into snapshot tables. Later source-table changes never rewrite a published plan.
Snapshot schema and immutability
- lab07.published_plans: id (PK), from_utc, to_utc, published_at_utc.
- lab07.published_plan_rows: plan_id (FK), route_id, route_name, scheduled_trip_count, next_departure_utc.
- Composite PK (plan_id, route_id) gives each plan at most one row per route.
- A stored route_name deliberately duplicates source data: historic plan names must not change on later renames. A route with zero departures has count 0 and next departure NULL.
- Snapshot reads project persisted values, not joins to current routes or trips. A LEFT JOIN preserves a published header even with no detail rows.
Consistency, validation and transaction boundaries
- TimeWindow.Validate() checks positive UTC intervals of no more than 24 hours and exact PostgreSQL-compatible microsecond endpoints before database access; caller-supplied window endpoints are never rounded.
- Cancellation and booking lock the same trip row to ensure their decisions use the current trip status. A cancelled trip is retained, not deleted. Request-ID locking plus the bookings.request_id primary key protects booking retries; identical retries return the original stored receipt and reusing the ID for another trip returns a conflict.
- The publication transaction includes checking the ID/window, computing the board values, adding the snapshot header and all rows, saving changes, and committing. The stable snapshot:{id} advisory lock coordinates publication retries. Same ID/window returns AlreadyPublished; different window raises a conflict. A BeforePublishCommit failure rolls back the entire write. The overview is calculated with one SQL statement in the transaction for a consistent statement-level view.
- Generated receipt/publication timestamps use the supplied TimeProvider; generated timestamps are reduced to PostgreSQL's microsecond precision so a receipt read after retry matches the first response.
- EF Core's change tracker persists commands, but read paths use projections and AsNoTracking() to avoid unnecessarily tracking entities. DatabaseSession.WriteAsync owns transaction/save/commit behavior.

## Read access pattern

The lazy baseline reads all routes and then loads each route's trips on first access. It filters the trips in memory. Eager loading with `Include` could reduce the round trips, but it would still transfer and materialize trip rows for a display that only needs the count and next departure.

The live board uses a single ordered SQL projection. PostgreSQL computes the count and earliest departure of scheduled trips for each route over the half-open UTC window. Starting from the routes table retains routes with no matching departures. The supplied `(route_id, scheduled_departure_utc) INCLUDE (status)` index can support the per-route lookup and time range. A single client command can still run many database-side operations.

A materialized view is another precomputation option, with the same window and freshness trade-off as the maintained summary. Refreshing a view to reflect later changes serves a different purpose from publishing a dispatch plan whose old name and departure values must remain available.

See the [measured comparison and test output](evidence/lecture07/README.md).
