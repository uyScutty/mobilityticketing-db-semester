function searchByTrip(cityId, fromStopId, toStopId, start, end) {

  // Stop ugyldigt input før vi spørger databasen
  if (!cityId || !fromStopId || !toStopId || end <= start) {
    return [];
  }

  // Søg direkte i documents
  // Vi har ikke længere departures[] array
  return db.getSiblingDB("mobility").journey_search_by_trip
    .find({
      cityId: cityId,
      fromStopId: fromStopId,
      toStopId: toStopId,
      status: "Scheduled",

      departureUtc: {
        $gte: start,
        $lt: end
      }
    })
    .sort({
      departureUtc: 1
    })
    .toArray();
}


// TEST

printjson(
  searchByTrip(
    "CPH",
    "STOP-NORREPORT",
    "STOP-AIRPORT",
    ISODate("2026-10-02T06:00:00Z"),
    ISODate("2026-10-02T07:00:00Z")
  )
);
