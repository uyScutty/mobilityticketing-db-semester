using System.Text.Json;
using StackExchange.Redis;

var source = new MongoJourneySearch();

var options = ConfigurationOptions.Parse("127.0.0.1:6379");

options.AbortOnConnectFail = false;
options.ConnectTimeout = 500;
options.AsyncTimeout = 500;
options.ConnectRetry = 1;
using var redis = await ConnectionMultiplexer.ConnectAsync(options);

var cache = redis.GetDatabase();


var request = new SearchRequest("CPH", "STOP-NORREPORT", "STOP-AIRPORT",
    DateTimeOffset.Parse("2026-10-02T06:00:00Z"),
    DateTimeOffset.Parse("2026-10-02T07:00:00Z"));

var eveningRequest = new SearchRequest(
    "CPH",
    "STOP-NORREPORT",
    "STOP-AIRPORT",
    DateTimeOffset.Parse("2026-10-02T18:00:00Z"),
    DateTimeOffset.Parse("2026-10-02T19:00:00Z"));    

var reversedRequest = new SearchRequest(
    "CPH",
    "STOP-AIRPORT",
    "STOP-NORREPORT",
    request.Start,
    request.End);  

var timezoneRequest = new SearchRequest(
    "CPH",
    "STOP-NORREPORT",
    "STOP-AIRPORT",
    DateTimeOffset.Parse("2026-10-02T08:00:00+02:00"),
    DateTimeOffset.Parse("2026-10-02T09:00:00+02:00"));  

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




// Next: replace the direct Fetch call with your cached search.

static string Instant(DateTimeOffset value)
    => value.UtcDateTime.ToString("O");

static string Part(string value)
    => Uri.EscapeDataString(value);

static string BuildKey(SearchRequest request)
{
    if (string.IsNullOrWhiteSpace(request.CityId))
{

    throw new ArgumentException("CityId cannot be empty");
}
    if (string.IsNullOrWhiteSpace(request.FromStopId))
{

    throw new ArgumentException("FromStopId cannot be empty");
}
    if (string.IsNullOrWhiteSpace(request.ToStopId))
{

    throw new ArgumentException("ToStopId cannot be empty");
}
    if (request.Start >= request.End)
{

    throw new ArgumentException("Start must be before End");
}

    return $"search:LAB06:v2:{Part(request.CityId)}:{Part(request.FromStopId)}:{Part(request.ToStopId)}:{Instant(request.Start)}:{Instant(request.End)}";
}

var key = BuildKey(request);

var cached = await cache.StringGetAsync(key);

List<Journey> result;

if (!cached.IsNull)
{
    // HIT: Brug JSON fra Redis
     result = JsonSerializer.Deserialize<List<Journey>>(cached.ToString())!;
}
else
{
    // MISS: Hent fra MongoDB
    result = await source.Fetch(request);
    var json = JsonSerializer.Serialize(result);
    await cache.StringSetAsync(
        key,
        json,
        TimeSpan.FromSeconds(20));

    // Gem i Redis
}

Console.WriteLine(cached.IsNull ? "Cache MISS" : "Cache HIT");    

Console.WriteLine($"MongoDB calls: {source.Calls}");


Console.WriteLine(BuildKey(request));
Console.WriteLine(BuildKey(eveningRequest));
Console.WriteLine(BuildKey(reversedRequest));
Console.WriteLine(BuildKey(request) == BuildKey(timezoneRequest) ? "Same key" : "Different keys");
Console.WriteLine(BuildKey(searchA));
Console.WriteLine(BuildKey(searchB));
Console.WriteLine(cached.IsNull ? "Cache MISS" : "Cache HIT");
