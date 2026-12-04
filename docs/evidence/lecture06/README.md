# Lecture 6 – Redis journey-search caching

MongoDB supplies the journey-search read model. Redis stores disposable search results for the C# cache-aside wrapper. PostgreSQL remains authoritative for seat reservations. The Lua counter experiment is separate from booking and cannot reserve a seat or create a ticket.

## Setup, reset and reproduction

Requirements for the existing C# project are Docker Desktop with Compose, the .NET 9 SDK, and Windows PowerShell or PowerShell 7. From the repository root, run the verification script against its isolated MongoDB 8 and Redis 7 containers.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File ./database/redis/lecture06/verify.ps1 `
    -OutputPath "$PWD/w41-results.txt"
```

From PowerShell 7 you can also invoke `./database/redis/lecture06/verify.ps1` directly. Choose a new output filename for each run. The script uses the `mobility-w41-verify` Compose project, binds MongoDB and Redis to loopback ports `37041` and `36441`, and loads the original W40 `LAB05:` fixture into that project. It stops services deliberately during the outage checks and stops both verification containers at the end. Rerunning the script reseeds the disposable fixture. It clears the exact cache keys under test and leaves unrelated projects and keys alone.

For the normal demo, use the repository's root Compose services and the default app endpoints.

```powershell
docker compose up -d --wait mongo redis
docker compose exec -T redis redis-cli PING
docker compose exec -T mongo mongosh --quiet --file /scripts/lecture05/reset.js
$key = 'search:LAB06:v2:CPH:STOP-NORREPORT:STOP-AIRPORT:2026-10-02T06:00:00.0000000Z:2026-10-02T07:00:00.0000000Z'
docker compose exec -T redis redis-cli DEL $key
dotnet run --project database/redis/lecture06/CacheLab
```

The normal demo connects to `127.0.0.1:27017` and `127.0.0.1:6379`. The verifier supplies `LAB06_MONGO_URL` and `LAB06_REDIS_ENDPOINT` for its separate services. Reset restores the MongoDB fixture. `DEL` clears the exact Redis search key so the next run starts cold.

## Cache key and cache-aside behavior

The key contains a namespace and format version, the city, ordered origin and destination, and both UTC endpoints. The time window distinguishes morning and evening requests. The origin and destination retain their order, ID parts are escaped, and equivalent instants normalize to the same UTC representation. Blank IDs and empty or reversed windows are rejected before a lookup.

`CachedJourneySearch` checks Redis first. A valid version-2 JSON envelope contains `schemaVersion`, `cachedAtUtc`, and `items`. An empty list is a valid result. If the key is missing or the envelope is invalid, the wrapper queries MongoDB and stores the result. A hit does not renew expiry. A Redis read error also falls through to MongoDB, and a Redis write error leaves the successful MongoDB response available to the caller. A MongoDB failure on a miss propagates as a search error.

The default is a **fixed 20-second TTL** for positive and empty results. This matches the lab's documented choice in the repository. Twenty seconds allows repeated searches to reuse a result while limiting how long an unchanged cache entry can stay visible. A shorter TTL raises source traffic. A longer TTL gives more reuse and allows stale results to persist longer.

## Verified observations

Captured on 4 December 2026 using MongoDB **8.0.1**, Redis **7.4.9**, and .NET SDK **9.0.321**. The build succeeded. NuGet emitted `NU1900` because it could not retrieve vulnerability data. See the [complete verification output](verification-output.txt) with local checkout paths shortened.

| Check | Observed result | MongoDB calls | Elapsed |
| --- | --- | ---: | ---: |
| Cold morning, then equivalent-offset warm search | Miss then hit, both returned `LAB05-T-OK` | 1 then 0 | 79 then 12 ms |
| Cold and warm evening | Miss then hit, both returned `[]` | 1 then 0 | 4 then 1 ms |
| Invalid JSON, v1 envelope, missing items, negative seat count | Each entry was rejected and replaced. The next request was a hit. | 1 then 0 for each | 4–11 ms to repair, 1–2 ms on the following hit |
| Redis stopped | Redis read and write failed. The search returned `LAB05-T-OK` from MongoDB. | 1 | 12,001 ms |
| MongoDB stopped, warm Redis key | Hit returned `LAB05-T-OK`. | 0 | 45 ms |
| MongoDB stopped, cold Redis key | `TimeoutException`, and Redis remained empty for this key. | 1 attempt | 2,049 ms |

Key checks confirmed timezone equivalence, direction and time-window separation, and escaping of delimiter-bearing IDs. Blank IDs and empty or reversed windows were rejected without a MongoDB call. Redis reported 19,996 ms remaining before the warm read and 19,717 ms after it. The read did not extend the TTL.

### Source changes

1. The test cached `LAB05-T-OK` and cancelled it in two MongoDB documents. A direct MongoDB search returned `[]` while the warm cache still returned the departure with zero additional MongoDB calls.
2. The key disappeared on its own 20,112 ms after starting the cache fill. The next search missed and fetched `[]` from MongoDB in one call. The following search hit the cached empty list.
3. The test restored the scheduled status in MongoDB. Redis still returned the cached `[]`. After deleting the exact key, the next request fetched `LAB05-T-OK` in one MongoDB call and the following request hit Redis.

### Cold batch and Lua

Eight simultaneous cold requests to the same key returned the expected departure and made eight MongoDB calls. The batch took 541 ms with an intentional 500 ms source delay. The next warm request took 1 ms and made no MongoDB call.

Two concurrent Lua decrements against a Redis counter starting at one returned `0` and `-1`. The stored counter stayed at `0` and a separate trip stayed at `10`. The script returned `availability unknown` for a missing key and rejected a non-integer counter. Redis route and stop `SET`, `GET`, and `DEL` checks passed as well.

Timings are individual observations on the disposable local fixture. In particular, the observed Redis-outage search took about 12 seconds despite the client's short configured timeouts. Fallback preserves the result, but callers must account for the delay from failed cache operations.

## Freshness and concurrency trade-offs

A departure can be cancelled in MongoDB while Redis still holds the previous response. The entry stays usable until expiry or exact-key deletion. The following miss reads MongoDB again. This applies to cached empty results too. A departure made available again can remain hidden until that cache entry expires or is deleted.

Explicit invalidation must follow the source update. A search that started before the update can still refill the cache with an older result after deletion. The lab uses expiry and manual deletion. Automatic invalidation, distributed locking, and per-key request coalescing are outside this implementation. Concurrent misses can all reach MongoDB before any one request fills Redis.

| Data | Example key | Source | TTL |
| --- | --- | --- | --- |
| Journey search results | `search:LAB06:v2:...` | MongoDB | 20 seconds, implemented |
| Trip availability counter | `availability:LAB06:TRIP-ONE` | PostgreSQL for authoritative availability | 5 seconds, proposed |
| Route description | `route:LAB06:LINE-M2` | PostgreSQL | 24 hours, illustrative |
| Stop description | `stop:LAB06:STOP-NORREPORT` | PostgreSQL | 24 hours, illustrative |

The counter uses a separate Redis key per trip. Zero means the cached count is sold out, while a missing key means unknown availability. Route and stop descriptions can tolerate longer expiry because they change less often. These TTLs are lab design choices.

## Assignment source

The [Lecture 6 starter](https://github.com/patrickstolc/mobilityticketing-lecture-6-starter/tree/bc55354be8eadd655a7dc1d1fbf9178b26f8c153) specifies the W40 fixture, cache key, cache-aside wrapper, failure handling, Lua script, and recorded observations. It refers to the separate Moodle implementation sheet. The verification here covers the public starter and the requested W41 experiments.
