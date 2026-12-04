# W45 verification evidence

## Single-session checks

Run on 4 December 2026 using PostgreSQL 17.12 (x86_64 Windows) in a disposable `mobility_l09` database. The native `postgres --single -j` runner executed the SQL from `database/setup.sql`, `sql/check.sql`, and `sql/verify-insert.sql`. The setup's `\ir` was expanded and its `psql` display/control lines were omitted for this runner. The README lists the normal Docker and `psql` commands.

| Check | Observed result |
| --- | --- |
| Supplied function checks | All SQL assertions completed. They cover successful booking, sold-out and cancelled or missing trips, unchanged IDs on exact replay, request conflicts, and rollback after a later failure. |
| Forced failure during the booking insert | Trigger observed the seat increment and raised `P4599`. The subsequent assertions found zero reserved seats and zero bookings for the failed request. |
| Fixture after the transactional checks | `T-LAST` had capacity `1`, reserved seats `0`, and bookings `0`. |

Selected output from the successful run

```text
PostgreSQL stand-alone backend 17.12
checkpoint = "REACHED: SETUP"
checkpoint = "REACHED: SUPPLIED CHECKS"
NOTICE:  Expected booking insert failure observed after seat update (P4599)
NOTICE:  PASS failed insert left 0 reserved seats and 0 bookings
checkpoint = "REACHED: INSERT ROLLBACK"
id = "T-LAST"
capacity = "1"
reserved_seats = "0"
bookings = "0"
```

## Concurrent checks

Run on 4 December 2026 in the Docker Compose `postgres:17` container using Windows PowerShell. The runner used separate PostgreSQL sessions and a third connection to query `pg_blocking_pids`. The table records committed state after each scenario.

| Scenario | Session A | Session B | Capacity | Reserved | Bookings |
| --- | --- | --- | ---: | ---: | ---: |
| Unsafe read/write | Committed booking 1 | Committed booking 2 from the same stale count | 1 | 1 | 2 |
| Two customers, last seat | Committed booking 1 | Waited on A, then returned `P4501` | 1 | 1 | 1 |
| Same request and payload | Committed booking 1 | Waited on A, then returned the existing booking 1 with `00000` | 1 | 1 | 1 |

Selected output from the [full terminal capture](concurrency-output.txt)

```text
[unsafe] A backend=276, B backend=278
A Observed reserved_seats=0; can_book=t
B Observed reserved_seats=0; can_book=t
A and B both committed bookings 1 and 2
Final capacity|reserved|bookings|request IDs = 1|1|2|unsafe-a,unsafe-b
[last-seat] A backend=298, B backend=299
A holds booking 1 in an open Read Committed transaction
pg_blocking_pids confirmed B was waiting on A before A committed
ERROR:  No bookable seat on trip T-LAST
B returned [B_SQLSTATE=P4501]
Final capacity|reserved|bookings|request IDs = 1|1|1|safe-a
[duplicate] A backend=321, B backend=320
A holds booking 1 in an open Read Committed transaction
pg_blocking_pids confirmed B was waiting on A before A committed
B returned [1 B_SQLSTATE=00000]
Final capacity|reserved|bookings|request IDs = 1|1|1|safe-a
PASS requested concurrency scenarios
```

The first reset notice means that the lab schema did not exist before the test. The `P4501` error is the assertion target for the competing customer. The runner completed all three scenarios.
