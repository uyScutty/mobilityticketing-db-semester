using System.Diagnostics;
using System.Text.Json;
using StackExchange.Redis;

var source = new MongoJourneySearch();

var options = ConfigurationOptions.Parse(
    Environment.GetEnvironmentVariable("LAB06_REDIS_ENDPOINT") ?? "127.0.0.1:6379");

options.AbortOnConnectFail = false;
options.ConnectTimeout = 500;
options.AsyncTimeout = 500;
options.ConnectRetry = 1;

using var redis = await ConnectionMultiplexer.ConnectAsync(options);

var cache = redis.GetDatabase();

var searchTtl = TimeSpan.FromSeconds(20);
var cachedSearch = new CachedJourneySearch(
    source,
    cache,
    searchTtl);

// Morning request
var request = new SearchRequest(
    "CPH",
    "STOP-NORREPORT",
    "STOP-AIRPORT",
    DateTimeOffset.Parse("2026-10-02T06:00:00Z"),
    DateTimeOffset.Parse("2026-10-02T07:00:00Z"));

if (args.Length > 0)
{
    await CacheVerification.Run(args.Single(), source, cache, cachedSearch, request, searchTtl);
    return;
}

// Evening request
var eveningRequest = new SearchRequest(
    "CPH",
    "STOP-NORREPORT",
    "STOP-AIRPORT",
    DateTimeOffset.Parse("2026-10-02T18:00:00Z"),
    DateTimeOffset.Parse("2026-10-02T19:00:00Z"));

// Reversed direction
var reversedRequest = new SearchRequest(
    "CPH",
    "STOP-AIRPORT",
    "STOP-NORREPORT",
    request.Start,
    request.End);

// Same UTC instant
var timezoneRequest = new SearchRequest(
    "CPH",
    "STOP-NORREPORT",
    "STOP-AIRPORT",
    DateTimeOffset.Parse("2026-10-02T08:00:00+02:00"),
    DateTimeOffset.Parse("2026-10-02T09:00:00+02:00"));

// Cache key collision tests
var searchA = request with
{
    FromStopId = "A:B",
    ToStopId = "C"
};

var searchB = request with
{
    FromStopId = "A",
    ToStopId = "B:C"
};

// Execute cached search
for (int i = 1; i <= 2; i++)
{
    Console.WriteLine($"\nSearch {i}");

    var stopwatch = Stopwatch.StartNew();

    var result = await cachedSearch.Search(request);

    stopwatch.Stop();

    Console.WriteLine(JsonSerializer.Serialize(result));
    Console.WriteLine($"MongoDB calls: {source.Calls}");
    Console.WriteLine($"Elapsed: {stopwatch.ElapsedMilliseconds} ms");
}

// Cache key tests
Console.WriteLine(CachedJourneySearch.BuildKey(request));

Console.WriteLine(CachedJourneySearch.BuildKey(eveningRequest));

Console.WriteLine(CachedJourneySearch.BuildKey(reversedRequest));

Console.WriteLine(
    CachedJourneySearch.BuildKey(request) ==
    CachedJourneySearch.BuildKey(timezoneRequest)
        ? "Same key"
        : "Different keys");

Console.WriteLine(CachedJourneySearch.BuildKey(searchA));

Console.WriteLine(CachedJourneySearch.BuildKey(searchB));
