\# Lecture 06 – Redis: Caching Journey Search



\## 1. Redis setup



Redis runs in Docker with persistence disabled because it is used as a disposable cache.



The Redis connection was verified using PING, which returned PONG.



MongoDB provides the journey search data, while Redis stores temporary search results.



\## 2. Cache key design



Example key:



`search:LAB06:v2:CPH:STOP-NORREPORT:STOP-AIRPORT:2026-10-02T06:00:00.0000000Z:2026-10-02T07:00:00.0000000Z`



The key contains the city, origin, destination, start time, end time and format version.



| Test | Result |

|---|---|

| Morning and evening | Different keys |

| Reversed direction | Different keys |

| Equivalent timestamps in different time zones | Same key |

| IDs containing separators | Different keys |



All four key comparisons produced the expected results.



An incomplete key without timestamps could return morning departures for an evening search.



Input validation rejects empty IDs and invalid time ranges.



\## 3. Cache-Aside implementation



The implementation separates responsibilities into:



\- Program.cs: application startup and experiments.

\- CachedJourneySearch.cs: cache keys, validation, caching and failure handling.

\- CachedSearchResult.cs: cache envelope.

\- MongoJourneySearch.cs: MongoDB queries and call counter.



The cache uses JSON with schemaVersion, cachedAtUtc and items.



The default TTL is configurable and set to 20 seconds. Reading an entry does not renew its expiry.



Invalid JSON, incorrect schema versions, missing items and invalid journey fields are rejected.



Empty lists are valid cache results.



\## 4. Cache experiments



| Test | First search | Second search | MongoDB calls, cumulative | First / second elapsed |

|---|---|---|---|---|

| Repeat search | MISS | HIT | 1 / 1 | 174 / 18 ms |

| Empty result | MISS | HIT | 1 / 1 | 194 / 20 ms |

| Invalid JSON | INVALID + MISS | HIT | 1 / 1 | 164 / 27 ms |

| Wrong schema version | INVALID + MISS | HIT | Passed, detailed output not retained | Not recorded |

| Missing items | INVALID + MISS | HIT | 1 / 1 | 212 / 11 ms |



The morning search returned LAB05-T-OK. The evening search returned an empty list.



The expiration experiment changed the remaining TTL to one second. Redis subsequently returned -2 for TTL, and the next search produced a cache miss and one MongoDB call.



Negative caching prevents repeated database queries for searches without matching departures.



The elapsed times are individual observations, not a controlled performance benchmark.



\## 5. Cache invalidation



The cache TTL was temporarily increased to five minutes.



LAB05-T-OK was cancelled in both matching documents in the MongoDB journey\_search collection.



| Search | Result |

|---|---|

| Direct MongoDB search | Empty list |

| Redis before invalidation | LAB05-T-OK |

| Redis after deletion – MISS | Empty list |

| Redis after deletion – HIT | Empty list |



Before invalidation, the passenger could still see the cancelled departure.



After deleting the exact cache key, the next request fetched the updated result from MongoDB.



If MongoDB had not yet received the cancellation, deleting the cache could still result in outdated data being cached again.



A concurrent search can also retrieve an old result before cancellation and write it into Redis after invalidation. This is a race condition.



Automatic invalidation and protection against this race were not implemented.



\## 6. Failure handling



The implementation handles Redis read and write exceptions separately.



Expected behaviour:



\- Redis read failure: fall back to MongoDB.

\- Redis write failure: return the successful MongoDB result.

\- MongoDB failure without a usable cached result: report a search error.



A failed search must not be represented as an empty result.



Failure handling was implemented, but the service outage experiments were not performed. Actual outage latency was therefore not measured.



\## 7. Concurrent requests and cache stampede



When multiple requests encounter the same missing cache key, they may all query MongoDB before the first result is cached.



This is known as a cache stampede.



A per-key lock or request coalescing could reduce duplicate database calls.



The concurrent request experiment was not performed, and optional stampede protection was not implemented.



\## 8. Atomic seat counter



Separate Redis keys were used for individual trips.



| Operation | Observed result |

|---|---|

| Read TRIP-ONE | 0 |

| Read TRIP-TWO | 10 |

| Read deleted key | Missing value |

| Decrement from one seat | 0 |

| Attempt another decrement | -1 |

| Read stored counter | 0 |

| Decrement missing key | availability unknown |



The Lua script decrement\_if\_positive.lua checks and decreases the counter atomically.



The counter never became negative during the experiment.



A stored zero means that the trip is sold out. A missing value means that availability is unknown.



A route/day key cannot distinguish separate departures with different availability.



Updating a Redis counter does not create a ticket, process payment or reserve a seat in PostgreSQL. Those operations require authoritative transaction handling.



\## 9. Redis design decisions



The route and stop SET, GET and DEL experiments completed successfully.



| Data | Example key | Example value | Proposed source | Chosen TTL |

|---|---|---|---|---|

| Search results | search:LAB06:v2:... | JSON journey results | MongoDB | 20 seconds |

| Trip availability | availability:LAB06:TRIP-ONE | 10 | PostgreSQL | 5 seconds |

| Route information | route:LAB06:LINE-M2 | Metro M2 | PostgreSQL | 24 hours |

| Stop information | stop:LAB06:STOP-NORREPORT | Norreport | PostgreSQL | 24 hours |



Search results and availability require shorter expiry times because they change frequently.



Route and stop information can use longer expiry times because they change less frequently.



Search entries should be invalidated when relevant departures change. Availability should be refreshed or invalidated when reservations or cancellations occur. Route and stop entries should be invalidated when their authoritative data changes.



Missing cache values should be fetched from their source database.



The proposed TTL values are design choices, not experimentally established optimal values.



Two passengers searching one minute apart would not normally share a cache entry with a 20-second TTL, unless another request refreshed the entry in the meantime. Sharing also requires matching search parameters.



\## Conclusion



Redis successfully reduced repeated MongoDB calls and supported caching, expiration, negative caching, invalid data recovery, manual invalidation and atomic counters.



Redis is an optimization layer rather than the authoritative database for ticket purchases.



The remaining limitations are the unperformed outage and concurrent request experiments.

