# Lecture 7 verification results

Captured on 4 December 2026 in an isolated Docker Compose project with [PostgreSQL 17.11](verified/postgres-version.txt) and .NET 8.0.32. The [lab README](../../../README.md) lists the reproduction commands. For this run, each Compose command used `-p mobility-w43-evidence`.

## Route-overview measurements

Both implementations read the same UTC window, `[06:00, 07:00)` on 23 October 2026. We ran `baseline` and `overview` after reset, added the scale fixture, and ran both commands again. The baseline and live board returned identical rows in the same order within each fixture.

| Data size | Read | Executed commands | Route entities | Trip entities | Raw output |
| --- | --- | ---: | ---: | ---: | --- |
| 4 routes / 9 trips | Lazy baseline | 5 | 4 | 9 | [SQL](verified/small-baseline.sql), [JSON](verified/small-baseline.json) |
| 4 routes / 9 trips | Live board | 1 | 0 | 0 | [SQL](verified/small-live.sql), [JSON](verified/small-live.json) |
| 200 routes / 100,000 trips | Lazy baseline | 201 | 200 | 100,000 | [SQL](verified/large-baseline.sql), [JSON](verified/large-baseline.json) |
| 200 routes / 100,000 trips | Live board | 1 | 0 | 0 | [SQL](verified/large-live.sql), [JSON](verified/large-live.json) |

The baseline loaded the routes in one query and issued one trip query per route, even for routes with no trips. It materialized every trip before applying the time and status filters in C#. The live query returned one DTO per route and had PostgreSQL calculate the scheduled count and earliest departure. The counters cover database reader commands and EF Core source-entity materializations for each measured read. They do not measure end-to-end latency.

On the scaled fixture, one separate `EXPLAIN (ANALYZE, BUFFERS)` run of the live query recorded 11.382 ms of PostgreSQL execution time and 1,556 shared-buffer hits. The count and earliest-departure subplans each ran 200 times and used `trips_route_window`, with zero heap fetches in this plan. This illustrates the difference between one client round trip and the work done within PostgreSQL. The single server-side timing does not establish a latency comparison with the baseline. [SQL with the captured UTC parameters](verified/large-live-plan.sql), [plan output](verified/large-live-plan.txt).

To reproduce the plan after loading the scale fixture, run this from the lab directory using the same Compose project.

```powershell
Get-Content -Raw ./docs/evidence/lecture07/verified/large-live-plan.sql |
    docker compose -p mobility-w43-evidence exec -T postgres psql -X -v ON_ERROR_STOP=1 -U mobility -d mobility_l07
```

## Booking, cancellation and snapshots

- Booking T201 with request `campus-1` returned [Booked](verified/book-first.txt). Repeating it returned [AlreadyBooked](verified/book-repeat.txt) with the same receipt and timestamp.
- [Cancelling T102](verified/cancel.txt) and [renaming R1](verified/rename.txt) changed [the live board](verified/small-live-after-changes.json) from City Loop with 2 departures and next at 06:00 UTC to City Ring with 1 departure and next at 06:20 UTC. A new [booking attempt for T102](verified/book-cancelled.txt) returned `Cancelled`, no receipt and exit code 2.
- The [morning snapshot](verified/snapshot-morning.json) still matched all four original live rows. The [revised snapshot](verified/snapshot-revised.json) matched all four changed live rows. Each stored read executed one SQL command and materialized zero Route or Trip entities.

## Test output

| Category | Passed | Failed | Raw output |
| --- | ---: | ---: | --- |
| Starter | 9 | 0 | [VSTest output](verified/tests-Starter.txt) |
| Acceptance | 38 | 0 | [VSTest output](verified/tests-Acceptance.txt) |
| Student | 4 | 0 | [VSTest output](verified/tests-Student.txt) |

The supplied suites include parameterized cases, so the executed totals exceed the counts of test methods. The [four student tests](../../../tests/MobilityTicketing.Lecture07.Tests/StudentTests.cs) cover these additional cases.

- Multiple bookings on one trip leave both live and newly published departure counts unchanged.
- A snapshot published with zero routes keeps its original header and zero rows after a route is added.
- A route rename trims surrounding spaces in stored data and in subsequent published values.
- Two booking calls for different trips with one request ID produce one receipt, one conflict, and one stored booking for the winner.

See the [design note](../../design.md) for the read/write paths, transaction boundaries and design trade-offs.
