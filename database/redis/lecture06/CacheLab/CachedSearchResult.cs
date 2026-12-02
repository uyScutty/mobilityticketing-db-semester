public record CachedSearchResult(
    int SchemaVersion,
    DateTimeOffset CachedAtUtc,
    List<Journey> Items);

    //cahche envelope with seachresults packed together with metadata