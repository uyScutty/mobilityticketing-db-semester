using System.Text.Json;
using StackExchange.Redis;

public sealed class CachedJourneySearch
{
    private readonly MongoJourneySearch source;
    private readonly IDatabase cache;
    private readonly TimeSpan ttl;

    public CachedJourneySearch(
        MongoJourneySearch source,
        IDatabase cache,
        TimeSpan ttl)
    {
        this.source = source;
        this.cache = cache;
        this.ttl = ttl;
    }

    private static string Instant(DateTimeOffset value)
        => value.UtcDateTime.ToString(
            "O",
            System.Globalization.CultureInfo.InvariantCulture);

    private static string Part(string value)
        => Uri.EscapeDataString(value);

    public static string BuildKey(SearchRequest request)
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

    private static bool IsValidJourney(Journey journey)
    {
        return journey != null &&
               !string.IsNullOrWhiteSpace(journey.CityId) &&
               !string.IsNullOrWhiteSpace(journey.RouteId) &&
               !string.IsNullOrWhiteSpace(journey.TripId) &&
               !string.IsNullOrWhiteSpace(journey.FromStopId) &&
               !string.IsNullOrWhiteSpace(journey.ToStopId) &&
               !string.IsNullOrWhiteSpace(journey.Currency) &&
               journey.DepartureUtc != default &&
               journey.ArrivalUtc >= journey.DepartureUtc &&
               journey.AvailableSeats >= 0 &&
               journey.Price >= 0;
    }

    public async Task<List<Journey>> Search(SearchRequest request)
    {
        var key = BuildKey(request);

        RedisValue cached = RedisValue.Null;

        // Try reading from Redis
        try
        {
            cached = await cache.StringGetAsync(key);
        }
        catch (RedisException)
        {
            Console.WriteLine("Cache UNAVAILABLE");
        }

        // Validate cached data
        if (!cached.IsNull)
        {
            try
            {
                var entry = JsonSerializer.Deserialize<CachedSearchResult>(
                    cached.ToString(),
                    new JsonSerializerOptions(JsonSerializerDefaults.Web));

                if (entry != null &&
                    entry.SchemaVersion == 2 &&
                    entry.CachedAtUtc != default &&
                    entry.Items != null &&
                    entry.Items.All(IsValidJourney))
                {
                    Console.WriteLine("Cache HIT");

                    return entry.Items;
                }
            }
            catch (JsonException)
            {
                // Invalid JSON
            }

            Console.WriteLine("Cache INVALID");
        }

        // Fetch from MongoDB
        Console.WriteLine("Cache MISS");

        List<Journey> result;

        try
        {
            result = await source.Fetch(request);
        }
        catch (Exception)
        {
            Console.WriteLine("Search ERROR");
            throw;
        }

        // Create cache envelope
        var newEntry = new CachedSearchResult(
            2,
            DateTimeOffset.UtcNow,
            result);

        var json = JsonSerializer.Serialize(
            newEntry,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));

        // Try writing to Redis
        try
        {
            await cache.StringSetAsync(key, json, ttl);
        }
        catch (RedisException)
        {
            Console.WriteLine("Cache WRITE FAILED");
        }

        return result;
    }
}