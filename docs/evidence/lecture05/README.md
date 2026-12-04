# Lecture 5 – MongoDB journey-search evidence

`journey_search` is a read model for looking up scheduled departures. PostgreSQL remains the source of truth for ticketing and reservations. W41 uses the same embedded collection and fixture to populate its Redis cache.

## Setup, reset and reproduction

Use Docker Desktop with Compose and Windows PowerShell or PowerShell 7. From the repository root, choose a new output file and run:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File ./database/mongodb/lecture05/verify.ps1 `
    -OutputPath "$PWD/w40-results.txt"
```

The verifier uses the `mobility-w40-verify` Compose project with MongoDB 8.0.1 and no published host port. It mounts the existing scripts read-only, seeds the fixture, runs assertions and demonstration scripts, resets the fixture, and stops its container. It returns an error if a stage fails. PowerShell 7 users can run `./database/mongodb/lecture05/verify.ps1` directly.

To reset and inspect the same fixture manually, run these from the repository root:

```powershell
$lab = @('-f', 'database/mongodb/lecture05/compose.verify.yaml', '-p', 'mobility-w40-verify')
docker compose @lab up -d --wait mongo
docker compose @lab exec -T mongo mongosh --quiet --file /scripts/lecture05/reset.js
docker compose @lab exec -T mongo mongosh --quiet --file /scripts/lecture05/search.js
docker compose @lab exec -T mongo mongosh --quiet --file /scripts/lecture05/search_bug.js
docker compose @lab stop mongo
```

Use the disposable instance for the mutation and alternative scripts. `reset.js` replaces the `LAB05:` fixture documents, restores their scheduled times and prices, and removes fixture rows from the alternative collection. `alternative.js` rebuilds its collection from scratch.

## Why this document boundary

Each embedded document groups one city, route, directed stop pair, and service date. A journey search starts with city and direction, then filters departures by a UTC window and scheduled status. A bucket co-locates the departures for that segment with the shared price and currency. The query unwinds the array, filters each departure, projects the fields used by W41, and orders the result by departure time. The window includes its start and excludes its end.

`setup.js` enforces required fields and BSON types for the journey and its embedded departures. For example, price uses Decimal128, timestamps use BSON dates, and seats use nonnegative integers. The fixture uses DKK and version 1. The schema checks shapes and values. It does not enforce uniqueness of the logical bucket beyond `_id`, require the service-date string to match every timestamp, or enforce that arrival follows departure.

Separate dotted predicates can accept a bucket where one departure has scheduled status and another departure is in the requested window. `$elemMatch` requires the same element to satisfy both conditions. This narrows the documents selected by `find`. The search still uses `$unwind` and a departure-level match to return only qualifying departures.

## Embedded and per-departure models

| Aspect | Embedded `journey_search` | Flat `journey_search_by_trip` |
| --- | --- | --- |
| Read shape | Grouped departures and shared metadata in a bucket. The pipeline unwinds and filters array elements. | Scheduled status and departure time are top-level fields. The query filters and sorts departure documents directly. |
| Updates | Trip changes use `arrayFilters`; a bucket price update changes the price shared by its embedded departures. | A departure update changes a top-level field. A price change can require updating many departure documents. |
| Duplication | A trip may be copied into several buckets when it serves several stop pairs. | The same trip can still have multiple stop-pair documents. Route, pricing, and stop metadata repeat on each row. |
| Growth | A busy bucket grows with the array. Bound the bucket or split it before approaching the document limit. | Additional departures create new documents and avoid a growing array in one document. More documents and indexes still have storage and write costs. |

The existing embedded model remains the W41 input. The flat experiment is a reasonable option if arrays become large or per-departure filters dominate. Either layout needs a propagation strategy when a trip appears under multiple stop pairs. The sample scripts maintain the copied read model locally. They do not implement synchronization with PostgreSQL or automatic invalidation of Redis.

## Indexes and BSON limits

The scripts define no secondary indexes. MongoDB’s default unique `_id` index supports document identity and exact-ID operations like the growth upsert. Journey-search filters use city, origin, destination, status, and departure time. A future index could put the embedded top-level city and stop-pair equalities first to narrow buckets before `$unwind`. For flat documents, an index on `(cityId, fromStopId, toStopId, status, departureUtc)` could support those equalities followed by a time range and ordered read. These are candidate indexes. The fixture alone is too small to establish production performance or write cost.

The existing growth script creates a 1,000-departure document from the fixture. The verifier measures original and grown BSON sizes on the server with `$bsonSize`. BSON payload bytes exclude storage-engine and index overhead. MongoDB limits an individual BSON document to 16 MiB. Array length also affects work before the document reaches that limit. [MongoDB BSON limits](https://www.mongodb.com/docs/manual/reference/limits/#bson-documents)

## Verified observations

Ran on 4 December 2026 against MongoDB 8.0.1. All 55 assertions across eight stages passed. The [full verification transcript](verification-output.txt) includes the MongoDB query results, write counts, and execution plans.

| Check | Observed result |
| --- | --- |
| Schema validation | A valid document was accepted. Seven invalid inserts and one invalid update were rejected with MongoDB code `121`. The rejected update preserved the Decimal128 price. |
| Journey search | The morning search returned `LAB05-T-OK`. It was excluded from `[06:00, 06:20)` and included when `06:20` was the lower bound. Cancelled departures were excluded, and the reverse direction, next service date, and unknown destination produced the expected distinct results. |
| Dotted predicates | Matched `LAB05:A` and `LAB05:B`. B has a scheduled departure outside the window and a cancelled departure inside it. |
| Same-element match | `$elemMatch` matched only `LAB05:A`. |
| Equivalent models | Both models returned the same projected values and departure ordering in five cases, including a multi-departure search. The six embedded fixture documents totalled 2,507 BSON bytes. Their ten flat counterparts totalled 3,336 bytes. |
| Index inventory and plans | Both collections had only `_id_`. The embedded city/origin/destination prefilter scanned six documents and returned three buckets. The flat scheduled departure filter scanned ten documents and returned one row. Both plans used `COLLSCAN` with zero keys examined. These are different read stages, so the document counts do not measure end-to-end speed. |
| Reset | Restored the six fixture documents and removed the flat copies and the growth document. |

### Changes to the journey data

- Flat cancellation matched and modified two copies. Both flat searches dropped the trip while the embedded airport search still returned it. The separate embedded update matched and modified two buckets. The airport and central searches then both became empty, and the reverse-direction trip remained.
- Moving `LAB05-T-OK` matched and modified two embedded buckets. Both copies changed to a 07:05 UTC departure and 07:25 UTC arrival. The trip left the original morning window and appeared in the later window for both destinations.
- The price update matched and modified four `CPH`/`LINE-M2` buckets. The airport search returned 40.00 DKK. A different route in CPH and the same route ID in another city both kept their original 36.00 DKK price.

### Document growth

| Embedded document | Departures | BSON bytes |
| --- | ---: | ---: |
| `LAB05:A` | 4 | 691 |
| `LAB05:GROWTH` | 1,000 | 123,007 |

The growth script and verifier agreed on 123,007 bytes for the grown document. These sizes describe this fixture's field values and structure. They are neither a maximum safe departure count nor a latency benchmark.

## Assignment source

The [Lecture 5 starter](https://github.com/patrickstolc/mobilityticketing-lecture-5-starter/tree/e4a3a425199dc8cb77ca18e7561449a922d36e24) supplies the fixture and templates for validation, journey search, the array predicate problem, updates, the alternative shape, and growth. The W40 checks exercise these tasks against MongoDB.
