using System.Diagnostics;
using System.Text.Json;
using MongoDB.Bson;
using MongoDB.Driver;
using StackExchange.Redis;

// The executable checks use the disposable LAB05 fixture and real Redis commands.
internal static class CacheVerification
{
    private const string ExpectedTrip = "LAB05-T-OK";

    public static async Task Run(string mode, MongoJourneySearch source, IDatabase redis,
        CachedJourneySearch search, SearchRequest request, TimeSpan ttl)
    {
        var mongoUrl = Environment.GetEnvironmentVariable("LAB06_MONGO_URL");
        if (string.IsNullOrWhiteSpace(mongoUrl) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LAB06_REDIS_ENDPOINT")))
        {
            throw new InvalidOperationException("Set both lab endpoints to the disposable verification services.");
        }

        var key = CachedJourneySearch.BuildKey(request);
        var evening = request with { Start = request.Start.AddHours(12), End = request.End.AddHours(12) };
        if (mode == "--prime")
        {
            await redis.KeyDeleteAsync(key);
            await Sample("Prime before MongoDB outage", source, search, request, 1, ExpectedTrip);
            return;
        }

        if (mode == "--verify-redis-down")
        {
            try
            {
                await redis.PingAsync();
                throw new InvalidOperationException("Redis must be stopped before this check.");
            }
            catch (RedisException e)
            {
                Console.WriteLine($"Redis PING failed as expected: {e.GetType().Name}");
            }

            await Sample("Redis down, MongoDB fallback", source, search, request, 1, ExpectedTrip);
            return;
        }

        if (mode == "--verify-mongo-down")
        {
            await Sample("MongoDB down, warm Redis hit", source, search, request, 0, ExpectedTrip);
            var coldKey = CachedJourneySearch.BuildKey(evening);
            await redis.KeyDeleteAsync(coldKey);
            var timer = Stopwatch.StartNew();
            try
            {
                await search.Search(evening);
                throw new InvalidOperationException("Expected a source failure on a cold search.");
            }
            catch (TimeoutException e)
            {
                Console.WriteLine($"Cold search failed: {e.GetType().Name}, elapsed={timer.ElapsedMilliseconds} ms, MongoDB attempts={source.Calls}");
                Check(source.Calls == 1 && !await redis.KeyExistsAsync(coldKey),
                    "A failed MongoDB search does not cache an empty result");
            }
            return;
        }

        if (mode != "--verify")
            throw new ArgumentException($"Unknown verification mode: {mode}");

        Console.WriteLine($"Redis PING: {await redis.PingAsync()}");
        Console.WriteLine($"Default search TTL: {ttl.TotalSeconds} seconds");

        var equivalent = request with
        {
            Start = request.Start.ToOffset(TimeSpan.FromHours(2)),
            End = request.End.ToOffset(TimeSpan.FromHours(2))
        };
        Check(key == CachedJourneySearch.BuildKey(equivalent), "Equivalent UTC instants share a key");
        Check(key != CachedJourneySearch.BuildKey(evening), "Morning and evening have different keys");
        Check(key != CachedJourneySearch.BuildKey(request with
        {
            FromStopId = request.ToStopId, ToStopId = request.FromStopId
        }), "Reversed direction has a different key");
        Check(CachedJourneySearch.BuildKey(request with { FromStopId = "A:B", ToStopId = "C" }) !=
              CachedJourneySearch.BuildKey(request with { FromStopId = "A", ToStopId = "B:C" }),
            "IDs containing separators cannot collide");
        Console.WriteLine($"Normalized key: {key}");

        SearchRequest[] invalidRequests =
        [
            request with { CityId = " " },
            request with { FromStopId = "" },
            request with { ToStopId = "" },
            request with { End = request.Start },
            request with { End = request.Start.AddMinutes(-1) }
        ];
        foreach (var invalid in invalidRequests)
        {
            try
            {
                await search.Search(invalid);
                throw new InvalidOperationException("Expected invalid request to be rejected.");
            }
            catch (ArgumentException e)
            {
                Console.WriteLine($"Rejected request: {e.Message}");
            }
        }
        Check(source.Calls == 0, "Invalid requests leave the MongoDB call counter at zero");

        await redis.KeyDeleteAsync(key);
        var valid = await Sample("Cold morning", source, search, request, 1, ExpectedTrip);
        var before = await redis.KeyTimeToLiveAsync(key);
        Check(before <= ttl && before > ttl - TimeSpan.FromSeconds(5), "Redis stores the default TTL");
        await Task.Delay(250);
        await Sample("Equivalent-time warm morning", source, search, equivalent, 0, ExpectedTrip);
        var after = await redis.KeyTimeToLiveAsync(key);
        Console.WriteLine($"PTTL before and after the hit: {before?.TotalMilliseconds} -> {after?.TotalMilliseconds} ms");
        Check(after > TimeSpan.Zero && after < before, "A hit does not slide expiration");

        await redis.KeyDeleteAsync(CachedJourneySearch.BuildKey(evening));
        await Sample("Cold evening (no departures)", source, search, evening, 1);
        await Sample("Warm evening (cached empty array)", source, search, evening, 0);

        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        foreach (var (name, value) in new[]
        {
            ("invalid JSON", "{broken"),
            ("schema v1", JsonSerializer.Serialize(new CachedSearchResult(1, DateTimeOffset.UtcNow, valid), json)),
            ("missing items", JsonSerializer.Serialize(new { schemaVersion = 2, cachedAtUtc = DateTimeOffset.UtcNow }, json)),
            ("negative seat field", JsonSerializer.Serialize(
                new CachedSearchResult(2, DateTimeOffset.UtcNow, [valid.Single() with { AvailableSeats = -1 }]), json))
        })
        {
            await redis.StringSetAsync(key, value, ttl);
            await Sample($"Repair {name}", source, search, request, 1, ExpectedTrip);
            await Sample($"Hit after repairing {name}", source, search, request, 0, ExpectedTrip);
        }

        var collection = new MongoClient(mongoUrl).GetDatabase("mobility")
            .GetCollection<BsonDocument>("journey_search");
        async Task ChangeStatus(string status)
        {
            var result = await collection.UpdateManyAsync(
                new BsonDocument { { "_id", new BsonRegularExpression("^LAB05:") }, { "departures.tripId", ExpectedTrip } },
                Builders<BsonDocument>.Update.Set("departures.$[trip].status", status),
                new UpdateOptions
                {
                    ArrayFilters = [new BsonDocumentArrayFilterDefinition<BsonDocument>(new BsonDocument("trip.tripId", ExpectedTrip))]
                });
            Console.WriteLine($"MongoDB status={status}: matched={result.MatchedCount}, modified={result.ModifiedCount}");
            Check(result.MatchedCount == 2, "Status update targets the two fixture documents");
        }

        await redis.KeyDeleteAsync(key);
        var expiry = Stopwatch.StartNew();
        await Sample("Populate before source change", source, search, request, 1, ExpectedTrip);
        try
        {
            await ChangeStatus("Cancelled");
            var direct = await new MongoJourneySearch().Fetch(request);
            Check(direct.Count == 0, "Direct MongoDB search no longer returns the cancelled departure");
            await Sample("Warm stale result after cancellation", source, search, request, 0, ExpectedTrip);

            while (await redis.KeyExistsAsync(key))
            {
                CheckExpiryTime(expiry, ttl);
                await Task.Delay(100);
            }
            Console.WriteLine($"Redis key expired without DEL after {expiry.ElapsedMilliseconds} ms (from before cache fill)");
            await Sample("Miss after expiry", source, search, request, 1);
            await Sample("Hit after expiry refresh", source, search, request, 0);

            await ChangeStatus("Scheduled");
            await Sample("Warm stale empty result after source restoration", source, search, request, 0);
            Check(await redis.KeyDeleteAsync(key), "Explicit DEL removed the stale result");
            await Sample("Miss after explicit invalidation", source, search, request, 1, ExpectedTrip);
            await Sample("Hit after explicit invalidation", source, search, request, 0, ExpectedTrip);
        }
        finally
        {
            await ChangeStatus("Scheduled");
            await redis.KeyDeleteAsync(key);
        }

        const int requestCount = 8;
        var callsBeforeRace = source.Calls;
        var race = Stopwatch.StartNew();
        source.DelayMilliseconds = 500;
        try
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var requests = Enumerable.Range(0, requestCount).Select(async _ =>
            {
                await gate.Task;
                return await search.Search(request);
            }).ToArray();
            gate.SetResult();
            var results = await Task.WhenAll(requests);
            var sourceCalls = source.Calls - callsBeforeRace;
            Console.WriteLine($"Cold batch: requests={requestCount}, MongoDB calls={sourceCalls}, source delay={source.DelayMilliseconds} ms, elapsed={race.ElapsedMilliseconds} ms");
            Check(results.All(result => result.Select(x => x.TripId).SequenceEqual([ExpectedTrip])),
                "All concurrent searches returned the expected departure");
            Check(sourceCalls > 1 && sourceCalls <= requestCount, "Overlapping cold requests duplicated MongoDB work");
        }
        finally
        {
            source.DelayMilliseconds = 0;
        }
        await Sample("Warm request after concurrent misses", source, search, request, 0, ExpectedTrip);

        await VerifyRedisCommands(redis);
    }

    private static void CheckExpiryTime(Stopwatch timer, TimeSpan ttl)
    {
        if (timer.Elapsed > ttl + TimeSpan.FromSeconds(10))
            throw new TimeoutException("The Redis key did not expire in the expected time window.");
    }

    private static async Task<List<Journey>> Sample(string title, MongoJourneySearch source,
        CachedJourneySearch search, SearchRequest request, int expectedCalls, params string[] expectedTrips)
    {
        var calls = source.Calls;
        var timer = Stopwatch.StartNew();
        var rows = await search.Search(request);
        var ids = rows.Select(row => row.TripId).ToArray();
        Console.WriteLine($"{title}: trips={JsonSerializer.Serialize(ids)}, MongoDB calls +{source.Calls - calls} (total {source.Calls}), elapsed={timer.ElapsedMilliseconds} ms");
        Check(source.Calls - calls == expectedCalls && ids.SequenceEqual(expectedTrips), title);
        return rows;
    }

    private static async Task VerifyRedisCommands(IDatabase redis)
    {
        var lua = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "decrement_if_positive.lua"));
        const string one = "availability:LAB06:VERIFY-ONE";
        const string two = "availability:LAB06:VERIFY-TWO";
        await redis.StringSetAsync(one, 1);
        await redis.StringSetAsync(two, 10);
        var results = await Task.WhenAll(redis.ScriptEvaluateAsync(lua, [one]), redis.ScriptEvaluateAsync(lua, [one]));
        var values = results.Select(result => (long)result).Order().ToArray();
        Console.WriteLine($"Parallel Lua decrements (sorted): [{string.Join(", ", values)}], stored={await redis.StringGetAsync(one)}");
        Check(values.SequenceEqual([-1L, 0L]) && (int)await redis.StringGetAsync(one) == 0 &&
              (int)await redis.StringGetAsync(two) == 10, "One decrement wins, stored zero stays zero and the other trip is unchanged");

        await redis.KeyDeleteAsync(one);
        await ExpectLuaError("availability unknown");
        await redis.StringSetAsync(one, "1.5");
        await ExpectLuaError("invalid availability");
        await redis.KeyDeleteAsync(one);
        await redis.KeyDeleteAsync(two);

        foreach (var (key, value) in new[]
        {
            ("route:LAB06:VERIFY-M2", "Metro M2"), ("stop:LAB06:VERIFY-NORREPORT", "Norreport")
        })
        {
            await redis.StringSetAsync(key, value, TimeSpan.FromHours(24));
            Check(await redis.StringGetAsync(key) == value && await redis.KeyDeleteAsync(key),
                $"Redis route or stop SET/GET/DEL for {key}");
        }

        async Task ExpectLuaError(string expected)
        {
            try
            {
                await redis.ScriptEvaluateAsync(lua, [one]);
                throw new InvalidOperationException($"Expected Lua error: {expected}");
            }
            catch (RedisServerException e) when (e.Message.Contains(expected, StringComparison.Ordinal))
            {
                Console.WriteLine($"PASS Lua returned {e.Message}");
            }
        }
    }

    private static void Check(bool success, string title)
    {
        if (!success) throw new InvalidOperationException($"FAIL {title}");
        Console.WriteLine($"PASS {title}");
    }
}
