# MobilityTicketing – Compulsory Assignment 2

This review covers W40, W41, W43, W44 and W45 on `semester-integration` at `b2786bd`. It uses the recorded lab results. PostgreSQL owns seat reservations, MongoDB supplies the journey-search read model, and Redis caches those search results.

## Implementations and recorded evidence

| Week | Implementation and checks | Recorded result |
| --- | --- | --- |
| W40 · NoSQL journey search | [Validator and fixture](database/mongodb/lecture05/setup.js), [embedded search](database/mongodb/lecture05/search.js), [flat model](database/mongodb/lecture05/journey_search_by_trip.js), [assertions](database/mongodb/lecture05/verify.js) | [55 passing assertions](docs/evidence/lecture05/README.md) cover validation, time-window boundaries, `$elemMatch`, and updates. Both layouts returned equivalent rows in five cases. The embedded growth sample went from 691 to 123,007 BSON bytes. |
| W41 · Redis caching | [Cache-aside wrapper](database/redis/lecture06/CacheLab/CachedJourneySearch.cs), [Lua counter](database/redis/lecture06/decrement_if_positive.lua), [verification script](database/redis/lecture06/verify.ps1) | [Live experiments](docs/evidence/lecture06/README.md) cover hits, misses, key validation, negative caching, invalid data, expiry, manual deletion, outages, and concurrent requests. |
| W43 · Route overview and database design | [Live DTO projection](labs/lecture07/src/MobilityTicketing.Lecture07/Queries/LiveRouteOverviewQuery.cs), [snapshot storage](labs/lecture07/database/postgres/lecture07/03-read-model.sql), [design note](labs/lecture07/docs/design.md), [test suite](labs/lecture07/tests/MobilityTicketing.Lecture07.Tests/) | [51 passing tests and saved SQL](labs/lecture07/docs/evidence/lecture07/README.md). Live and lazy reads returned the same rows. Executed reads dropped from 5 to 1 on the small fixture and from 201 to 1 at scale. Published plans preserved their earlier values. |
| W44 · Departure query optimization | [UTC range rewrite](labs/lecture08/queries/candidate.sql), [partial composite index](labs/lecture08/queries/indexes.sql), [comparison runner](labs/lecture08/run.sh), [partition checks](labs/lecture08/queries/partitioning.sql) | [Measurement table and index decision](labs/lecture08/docs/evidence.md). Median execution time dropped from 10.606 to 0.142 ms for R-7 and from 19.602 to 0.135 ms for R-0 on the fixture. |
| W45 · Booking transactions | [Booking function](labs/lecture09/sql/book.sql), [single-session checks](labs/lecture09/sql/check.sql), [insert rollback test](labs/lecture09/sql/verify-insert.sql), [concurrency runner](labs/lecture09/race.ps1) | [Transaction evidence](labs/lecture09/docs/evidence.md) shows one booking and one rejection for the last seat. The duplicate request returned the same booking ID, and the forced insert failure left no seat reservation or booking. |

### W44 evidence check

The eight departure-plan captures contain five measured runs each. The recorded medians, ranges, buffer counts, and plan choices match the [raw captures](labs/lecture08/docs/). The [partition transcript](labs/lecture08/docs/partition-plans.txt) shows 40,889 October events in both layouts and 12 ticket-history events with zero differences. The October query pruned to one partition. The ticket lookup scanned all three. The evidence notes report that the departure equality checks passed. The standalone `check` console output is absent from the archive.

## Setup and reset

Use Docker Compose with disposable lab databases. W40 and W41 use Windows PowerShell or PowerShell 7 to run their verifiers. W41 also needs the .NET 9 SDK. The commands below are for reproducing individual labs.

Run **W40 and W41** from the repository root.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File ./database/mongodb/lecture05/verify.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File ./database/redis/lecture06/verify.ps1
```

Each verifier starts its own Compose project and reloads the `LAB05` fixture. The [W40 guide](docs/evidence/lecture05/README.md#setup-reset-and-reproduction) gives manual MongoDB reset commands. The [W41 guide](docs/evidence/lecture06/README.md#setup-reset-and-reproduction) also shows how to delete the exact cache key for a cold search.

**W43** runs from `labs/lecture07`. Start PostgreSQL with `docker compose up -d --wait postgres`, then run `docker compose build app tests` and `docker compose run --rm app reset`. The [lab guide](labs/lecture07/README.md#mobilityticketing-lecture-7-lab) gives the three test filters and the `baseline`, `overview`, and `scale` command order.

Run **W44 and W45** from `labs/lecture08` and `labs/lecture09`, respectively. Use the same startup sequence in either directory.

```sh
docker compose up -d --wait postgres
docker compose exec -T postgres bash /lab/run.sh reset
docker compose exec -T postgres bash /lab/run.sh check
```

For [W44](labs/lecture08/README.md), collect the baseline and rewrite before applying an experimental index. To reproduce the route-only stage, run `CREATE INDEX idx_trips_route ON lab08.trips (route_id);` in `mobility_l08`. Then the runner's `indexes` command removes it and installs the chosen partial index. For [W45](labs/lecture09/README.md#run-the-checks), follow `check` with `verify-insert` on the reset fixture and run `race.ps1` for the two-session scenarios. Stop each PostgreSQL lab from its own directory with `docker compose stop`.

## Two design decisions

### Cache-aside with fixed expiry and manual invalidation

A search reads Redis first and populates it from MongoDB on a miss. The fixed 20-second TTL also covers empty results, and hits leave the expiry countdown running. After cancellation, the cached trip remained visible until expiry. After restoration, deleting the exact key after the MongoDB update made the next search fresh. A shorter TTL would reduce the stale window and increase source traffic. Write-through or event-driven invalidation could refresh sooner, but each requires identifying affected search keys and handling missed updates or stale refills. [W41 evidence](docs/evidence/lecture06/README.md#source-changes)

### Read Committed with an atomic conditional `UPDATE`

The booking transaction updates a scheduled trip only while `reserved_seats < capacity`, then inserts the booking in the same transaction. The update locks the trip row. The second writer waits and PostgreSQL rechecks the predicate after the winner commits. A `SELECT FOR UPDATE` followed by a check and update would also work and could suit several decisions on the locked row. The conditional update combines this lab's single capacity decision with the write. A separate request-ID advisory lock handles idempotent retries. [W45 transaction and race evidence](labs/lecture09/docs/evidence.md)

## One measured limitation

Eight simultaneous cold searches for the same key made eight MongoDB calls. The batch took 541 ms with an intentional 500 ms source delay. The next warm request made zero source calls. Per-key request coalescing could let one in-flight MongoDB fetch serve the waiting requests and should be tested for failures and timeouts before adoption. [W41 cold-batch transcript](docs/evidence/lecture06/verification-output.txt)

## Submission checklist

- [x] All five integrated implementations, checks, and existing evidence are linked.
- [x] W44 archived plans and summary figures are consistent. The distinction between reported departure checks and recorded raw output is documented.
- [x] Setup and reset paths, two design decisions, and one measured limitation are included.
- [x] [Compulsory assignment 1](COMPULSORY-REVIEW.md) and its evidence remain available.
- [ ] Confirm any extra checklist items or submission fields in Moodle against the final commit. The separate Moodle assignment instructions and the [linked W44 task page](https://app.notion.com/p/Query-Optimization-3b302628a6028055b11ff193efea11bf) were unavailable for this review.
