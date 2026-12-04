const journeyDocuments = db.getSiblingDB("mobility").journey_search;
const searchScope = {
  cityId: "CPH",
  fromStopId: "STOP-NORREPORT",
  toStopId: "STOP-AIRPORT"
};
const departureWindow = {
  $gte: ISODate("2026-10-02T06:00:00Z"),
  $lt: ISODate("2026-10-02T07:00:00Z")
};

// Separate dotted conditions can match different departures.
const dottedMatches = journeyDocuments.find({
  ...searchScope,
  "departures.status": "Scheduled",
  "departures.departureUtc": departureWindow
}, { _id: 1 }).sort({ _id: 1 }).toArray();

// Both conditions now have to match one departure in the array.
const elemMatches = journeyDocuments.find({
  ...searchScope,
  departures: {
    $elemMatch: { status: "Scheduled", departureUtc: departureWindow }
  }
}, { _id: 1 }).sort({ _id: 1 }).toArray();

printjson({ dottedMatches, elemMatches });
