# W45 — PostgreSQL transactions

This lab uses the instructor's [Lecture 9 starter](https://github.com/patrickstolc/mobilityticketing-lecture-9-starter/tree/b971b6e75bdd5e42dd9c1bc28da89c3050c4fb5a). It keeps the `lab09.book(request_id, passenger_id, trip_id) RETURNS bigint` contract and the supplied PostgreSQL fixture. The durable ticket for this lab is the row in `lab09.bookings`.

## Setup and reset

Run from `labs/lecture09` with Docker Compose and either Windows PowerShell or PowerShell 7.

```powershell
docker compose up -d --wait postgres
docker compose exec -T postgres bash /lab/run.sh reset
```

The container runs PostgreSQL 17 with database `mobility_l09` and user `mobility`. The fixture uses trust authentication on its private Compose network with no published host port. Use it only as a disposable lab database. The reset recreates `lab09` and discards its bookings. End any open transactions first. `docker compose stop` stops the lab and preserves its data.

## Run the checks

```powershell
docker compose exec -T postgres bash /lab/run.sh check
docker compose exec -T postgres bash /lab/run.sh verify-insert
powershell -NoProfile -ExecutionPolicy Bypass -File ./race.ps1
docker compose exec -T postgres bash /lab/run.sh inspect
```

Use `pwsh -NoProfile -File ./race.ps1` if you have PowerShell 7. The `check` command runs the instructor's single-session assertions, including a failure after booking. Run `verify-insert` on a reset fixture. It forces the insert to fail after the seat update, checks both effects were rolled back, and removes the test trigger on rollback. `race.ps1` resets `lab09` before each experiment and checks three scenarios.

- `unsafe` uses the starter's stale read/write SQL. Both clients read the empty trip before either writes. Each then commits a booking, so a one-seat trip ends up with two bookings and a counter of one.
- `last-seat` leaves A's booking uncommitted. B submits a different request for the same trip. The observer uses `pg_blocking_pids` to prove B is waiting on A before A commits. B must receive `P4501`, and the final counter and booking count must both be one.
- `duplicate` repeats the overlap with the same request ID and payload. B must return A's original booking ID and the final counts must still be one.

Use `-Scenario last-seat` (or `unsafe` or `duplicate`) to run just one experiment. The script also accepts `-Psql <path>` for a local PostgreSQL 17 test server. In that mode set `PGHOST` and `PGPORT` as needed, and use only a disposable `mobility_l09` database with the `mobility` role. See [the recorded run](docs/evidence.md).

## Transaction and isolation

In an interactive PostgreSQL session, a caller can book and commit like this.

```sql
BEGIN ISOLATION LEVEL READ COMMITTED;
SELECT lab09.book('request-1', 'passenger-A', 'T-LAST');
COMMIT;
```

A single autocommitted call is also a transaction. With an explicit transaction, roll back after an error and give the caller a successful result only once the commit succeeds.

1. Validate the IDs and take a transaction-scoped advisory lock for the request ID. An identical replay returns the stored booking ID even when the trip is now full or cancelled. The same ID with a different passenger or trip raises `P4502`.
2. Increment the trip counter only if the trip is scheduled and `reserved_seats < capacity`. PostgreSQL locks the row for the update. If A updates first, B waits and PostgreSQL rechecks the predicate against A's committed row. An update that touches zero rows raises `P4501`.
3. Insert the booking in the same transaction. Commit makes the seat and booking visible together. A failed insert or a later rollback undoes both changes.

The invariant for writes through this function is `0 <= reserved_seats <= capacity`, with one persisted booking per successful seat increment. The table check enforces the counter bounds, and the unique request ID guards the replay identity. The request lock and the trip-row update protect different things. Distinct requests do not need to agree on a request lock to compete correctly for the same trip. [PostgreSQL 17 transaction isolation](https://www.postgresql.org/docs/17/transaction-iso.html)

## Alternatives and limits

- `SELECT … FOR UPDATE` could lock the trip before reading status and capacity. It makes sense if several decisions need the locked row. The conditional update combines the single capacity decision with the write, so it avoids a separate locking read.
- A plain `SELECT` followed by an update based on the saved count leaves room for both clients to book from the same observation. The supplied unsafe experiment demonstrates this. Serializable isolation can detect such conflicts when transactions are written to read and update the database state, but it requires whole-transaction retries. This lab uses Read Committed and protects the relevant rows directly.
- After a transient deadlock (`40P01`) or serialization failure (`40001`), roll back and retry the whole transaction with a bounded delay and the same request ID. If the commit outcome is unknown, reconnect and replay the same ID and payload. `P4501` means the trip is currently unavailable, and `P4502` is a request conflict. The SQL function leaves retry scheduling to its caller.
- This fixture reserves one seat per booking. It does not model payments, refunds, or releasing already-booked seats on cancellation. Direct writes to fixture tables can bypass the booking-to-counter invariant. Redis is outside the purchase path.
