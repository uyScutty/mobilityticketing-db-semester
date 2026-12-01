# Query optimization notes – Lecture 08

## Baseline and prediction

The departure search returns the first 20 scheduled trips for a selected route and UTC day, ordered by departure time and ID.

The baseline performs a sequential scan of all 120,008 trips, filters the rows and sorts the matching departures before applying LIMIT 20.

Our prediction was that rewriting the date condition as a half-open UTC range would reduce expression evaluation work and make the query more suitable for index-based access.

We expected a route-only index to benefit R-7 more than R-0 because R-7 is more selective. A composite partial index was expected to reduce filtering, buffer accesses and sorting for both routes.

## Measurement results

Each departure search was measured five times after a warm-up. The median and range use Execution Time in milliseconds.

| Route | Query / active index | Median ms | Range ms | Scan / filter / sort observation | Shared hit / read | Check |
|---|---|---:|---|---|---|---|
| R-7 | Baseline / primary key | 10.606 | 10.073–13.686 | Seq Scan, 119970 removed, quicksort | 1007 / 0 | PASS |
| R-7 | Rewrite / primary key | 8.072 | 7.824–8.802 | Seq Scan, 119970 removed, quicksort | 1007 / 0 | PASS |
| R-7 | Rewrite / route-only | 2.151 | 2.093–2.310 | Bitmap Scan, 3299 removed, quicksort | 1011 / 0 | PASS |
| R-7 | Rewrite / chosen index | 0.142 | 0.135–0.162 | Index Scan, no separate filter or sort | 23 / 0 | PASS |
| R-0 | Baseline / primary key | 19.602 | 19.293–20.382 | Seq Scan, 119017 removed, top-N heapsort | 1007 / 0 | PASS |
| R-0 | Rewrite / primary key | 8.599 | 8.050–9.162 | Seq Scan, 119017 removed, top-N heapsort | 1007 / 0 | PASS |
| R-0 | Rewrite / route-only | 11.225 | 10.283–11.381 | Seq Scan, index not selected | 1007 / 0 | PASS |
| R-0 | Rewrite / chosen index | 0.135 | 0.129–0.142 | Index Scan, no separate filter or sort | 24 / 0 | PASS |

## Observations

### Query rewrite

The original query converted the departure timestamp into a UTC date. The rewritten query compares the timestamp directly against an inclusive start and exclusive end.

The rewrite retained the sequential scan and sorting but improved execution times and row estimates.

For R-7, the estimated number of matching rows improved from 16 to 34, compared with 38 actual rows.

For R-0, the estimate improved from 416 to 897, compared with 991 actual rows.

The number of accessed buffers remained unchanged.

### Route-only index

The route-only index produced different execution plans depending on the selected route.

For R-7, PostgreSQL selected a Bitmap Index Scan followed by a Bitmap Heap Scan. It identified 3337 candidate rows and removed 3299 through filtering.

However, these candidates were distributed across all 1001 heap blocks. Therefore, the number of buffer accesses did not decrease, despite the improvement in execution time.

For R-0, PostgreSQL retained the Sequential Scan because the route-only index was estimated to be less beneficial for the less selective route.

The higher measured execution time for R-0 cannot necessarily be attributed to the index because its execution plan remained unchanged.

### Multicolumn partial index

The chosen index supports the route equality condition, the departure timestamp range and the required ordering by departure timestamp and ID.

The partial predicate restricts the index to scheduled trips.

Both routes use an Index Scan without a separate Sort or Filter node. The scan delivers 20 rows before the Limit stops execution.

Compared with the baseline:

- R-7 execution time decreased from 10.606 ms to 0.142 ms.
- R-0 execution time decreased from 19.602 ms to 0.135 ms.
- R-7 buffer accesses decreased from 1007 to 23.
- R-0 buffer accesses decreased from 1007 to 24.

All correctness checks passed, including full-day comparisons and UTC boundary cases.

## Keep or remove?

### Index sizes

- Primary key: 2640 kB
- Route-only index: 832 kB
- Chosen index: 4408 kB

### Index to keep

```sql
CREATE INDEX idx_trips_scheduled_search
ON lab08.trips (route_id, scheduled_departure_utc, id)
WHERE status = 'Scheduled';
```

The primary-key index is retained.

### Evidence supporting the decision

The chosen index provides substantially lower execution times and fewer buffer accesses for both routes. It also removes the need for separate sorting.

### Rejected alternative

The route-only index was rejected because it only improved the selective route R-7. PostgreSQL did not select it for R-0, and it did not remove the need for date filtering or sorting.

### Storage and maintenance costs

The chosen index requires more storage than the route-only index.

For write operations:

- **Insert:** A new scheduled trip must also be added to the partial index.
- **Reschedule:** Changing the departure timestamp of a scheduled trip requires a new index entry reflecting the changed timestamp.
- **Cancel:** Changing a trip from Scheduled to Cancelled removes it logically from the partial index. Obsolete index entries can subsequently be cleaned up by vacuum.

The route-only index also requires maintenance when trips are inserted. Rescheduling and cancellation do not directly change its indexed key or membership.

These costs are expected consequences of index maintenance. Write performance was not measured in this experiment.

## AI second opinion

We first designed a multicolumn partial index ourselves and then requested an independent AI recommendation.

### Prompt

I am optimizing a departure search in PostgreSQL 17. The table contains 120,008 trips across three months.

Table definition:

```sql
CREATE TABLE lab08.trips (
    id bigint PRIMARY KEY,
    route_id text NOT NULL,
    scheduled_departure_utc timestamptz NOT NULL,
    status text NOT NULL
        CHECK (status IN ('Scheduled', 'Cancelled'))
);
```

Existing indexes:

- trips_pkey (id)
- idx_trips_route (route_id)

Query:

```sql
SELECT id, route_id, scheduled_departure_utc, status
FROM lab08.trips
WHERE route_id = :'route_id'
  AND status = 'Scheduled'
  AND scheduled_departure_utc >=
      (:'query_day'::date::timestamp AT TIME ZONE 'UTC')
  AND scheduled_departure_utc <
      ((:'query_day'::date + 1)::timestamp AT TIME ZONE 'UTC')
ORDER BY scheduled_departure_utc, id
LIMIT :result_limit;
```

Baseline execution plan for R-7 (abbreviated):

```text
Limit (cost=3701.50..3701.54 rows=16 width=30)
  (actual time=10.574..10.579 rows=20 loops=1)
  Buffers: shared hit=1007
  -> Sort
       Sort Key: scheduled_departure_utc, id
       Sort Method: quicksort Memory: 27kB
       -> Seq Scan on trips
            (actual time=0.207..10.538 rows=38 loops=1)
            Filter: route_id = 'R-7'
                    AND status = 'Scheduled'
                    AND (scheduled_departure_utc AT TIME ZONE 'UTC')::date = '2026-10-23'
            Rows Removed by Filter: 119970
            Buffers: shared hit=1001
Execution Time: 10.606 ms
```

The route-only index improves R-7 but is not used for the busier route R-0.

Recommend one candidate index to replace the route-only index while keeping the primary key.

Explain the column order, expected effect on filtering, sorting, buffer accesses and LIMIT 20, as well as storage and maintenance costs when inserting, rescheduling and cancelling trips.

### AI recommendation

The AI recommended the following partial composite index:

```sql
CREATE INDEX idx_trips_route_dep_sched
ON lab08.trips (route_id, scheduled_departure_utc, id)
WHERE status = 'Scheduled';
```

The AI also recommended dropping the route-only index after confirming the new plans.

### Our decision

We accepted the suggested index design because it matched our own proposed solution.

However, we removed the route-only index before measuring the new index to ensure that the two experimental indexes were tested separately.

The correctness checks and measured execution plans confirmed our decision.

## Partitioning

The experiment compares an ordinary validation table with a monthly partitioned table containing the same 120,000 validation events.

| Read | Plain-table plan | Partitions actually accessed | Same result? |
|---|---|---|---|
| October count | Index Only Scan | validations_oct | Yes, 40889 |
| Ticket 100 history | Sequential Scan and Sort | validations_sep, validations_oct, validations_nov | Yes, 12 |

### Performance results

| Read | Plain ms | Monthly ms | Plain shared hits | Monthly shared hits |
|---|---:|---:|---:|---:|
| October count | 7.640 | 7.409 | 198 | 261 |
| Ticket history | 7.052 | 6.891 | 771 | 766 |

The ticket-history comparison reported zero differences.

### Monthly reporting

PostgreSQL accesses only validations_oct because the UTC date range matches the October partition boundaries.

September and November are excluded through partition pruning.

However, the ordinary table already has an effective primary-key index beginning with validated_utc. Its Index Only Scan requires zero heap fetches and accesses fewer buffers than the partitioned alternative.

Therefore, monthly partitioning is not necessarily required solely to improve this report.

### Ticket support

The ticket-history query filters by ticket_id without restricting validated_utc.

PostgreSQL cannot exclude any monthly partition and must access all three.

The partitioned table returns:

- September: 4 events
- October: 3 events
- November: 5 events

Both layouts examine 120,000 rows.

A dedicated index on ticket_id could be a more relevant optimization for this workload, but this alternative was not tested.

### Monthly retention

Monthly partitioning would be useful if the operator regularly needs to remove old months.

An entire old partition can be detached or dropped instead of deleting its rows individually.

However, partitioning introduces additional schema maintenance and potentially more complex queries and planning across multiple partitions.

### Final partitioning decision

For the two measured reads alone, the results do not demonstrate a compelling need for monthly partitioning.

We would consider monthly partitioning if reporting by date and monthly data retention were important operational requirements.

The partition comparison contains only one measured execution per plan, so the small timing differences are not sufficient to establish a reliable performance advantage.

## Conclusion

Query optimization should be based on the actual workload and measured execution plans rather than assuming that every index or partition improves performance.

For the departure search, the multicolumn partial index provides the strongest measured improvement.

For validation history, monthly partitioning supports date-based pruning and retention but does not reduce the number of rows examined when searching for a ticket across all months.
