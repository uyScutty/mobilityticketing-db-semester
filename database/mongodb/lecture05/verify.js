// Called by verify.ps1 after each step in the disposable MongoDB project.
const fixture = db.getSiblingDB("mobility");
const journeys = fixture.journey_search;
const flat = fixture.journey_search_by_trip;
const stage = process.env.LAB05_STAGE;
const scripts = "/scripts/lecture05/";
const airport = ["CPH", "STOP-NORREPORT", "STOP-AIRPORT"];
const central = ["CPH", "STOP-NORREPORT", "STOP-CENTRAL"];
const reverse = ["CPH", "STOP-AIRPORT", "STOP-NORREPORT"];
const trip = "LAB05-T-OK";
const morning = [at("06:00"), at("07:00")];

function at(time, day = "02") {
  return ISODate("2026-10-" + day + "T" + time + ":00Z");
}

function equal(actual, expected, label) {
  const values = JSON.stringify(actual);
  assert(values === JSON.stringify(expected),
    label + ", expected=" + JSON.stringify(expected) + ", actual=" + values);
  print("PASS " + label + " => " + values);
}

function ids(rows) {
  return rows.map(row => row.tripId);
}

function rejectDocument(write, label) {
  let code;
  try {
    write();
  } catch (error) {
    code = error.code;
  }
  equal(code, 121, label + " (DocumentValidationFailure)");
}

function comparisonRow(row) {
  return [row.cityId, row.routeId, row.fromStopId, row.toStopId, row.tripId,
    row.departureUtc.toISOString(), row.arrivalUtc.toISOString(),
    Number(row.availableSeats), row.price.toString(), row.currency];
}

function tripCopies() {
  return journeys.find({ "departures.tripId": trip }, { departures: 1 })
    .sort({ _id: 1 }).toArray().map(row => {
      const departure = row.departures.find(item => item.tripId === trip);
      return [row._id, departure.status, departure.departureUtc.toISOString(), departure.arrivalUtc.toISOString()];
    });
}

function documentSizes() {
  return journeys.aggregate([
    { $match: { _id: { $in: ["LAB05:A", "LAB05:GROWTH"] } } },
    { $sort: { _id: 1 } },
    { $project: { bytes: { $bsonSize: "$$ROOT" }, departures: { $size: "$departures" } } }
  ]).toArray();
}

function totalBytes(collection) {
  return collection.aggregate([
    { $group: { _id: null, documents: { $sum: 1 }, bytes: { $sum: { $bsonSize: "$$ROOT" } } } }
  ]).toArray()[0];
}

function recordAccess(collection, filter, label) {
  const indexes = collection.getIndexes().map(index => ({ name: index.name, key: index.key }));
  equal(indexes, [{ name: "_id_", key: { _id: 1 } }], label + " index inventory");
  const explain = collection.find(filter).explain("executionStats");
  const plan = explain.queryPlanner.winningPlan;
  printjson({
    label,
    plan: plan.queryPlan ?? plan,
    docsExamined: explain.executionStats.totalDocsExamined,
    keysExamined: explain.executionStats.totalKeysExamined,
    returned: explain.executionStats.nReturned
  });
}

print("Verification stage: " + stage);
if (["baseline", "compare", "flat-cancelled", "cancelled", "moved", "priced"].includes(stage)) {
  load(scripts + "search.js");
}
if (["compare", "flat-cancelled"].includes(stage)) {
  load(scripts + "journey_search_by_trip.js");
}

switch (stage) {
  case "baseline": {
    print("MongoDB server " + fixture.version());
    equal(journeys.countDocuments({ _id: /^LAB05:/ }), 6, "Six fixture documents");
    const options = fixture.getCollectionInfos({ name: "journey_search" })[0].options;
    equal([options.validationLevel, options.validationAction], ["strict", "error"], "Strict schema validation");

    const original = journeys.findOne({ _id: "LAB05:A" });
    const sample = { ...original, _id: "LAB05:VALIDATION" };
    journeys.insertOne(sample);
    equal(journeys.deleteOne({ _id: sample._id }).deletedCount, 1, "Valid typed document accepted and then removed");
    const { fromStopId: removed, ...missingStop } = sample;
    const cases = [
      [missingStop, "Missing origin rejected"],
      [{ ...sample, price: "36.00" }, "String price rejected"],
      [{ ...sample, currency: "EUR" }, "Unsupported currency rejected"],
      [{ ...sample, departures: original.departures[0] }, "Scalar departure rejected"],
      [{ ...sample, departures: [{ ...original.departures[0], availableSeats: NumberInt(-1) }] },
        "Negative seats rejected"],
      [{ ...sample, departures: [{ ...original.departures[0], status: "Soon" }] },
        "Invalid departure status rejected"],
      [{ ...sample, departures: [{ ...original.departures[0], departureUtc: "2026-10-02T06:00:00Z" }] },
        "String departure time rejected"]
    ];
    for (const [invalid, label] of cases) {
      rejectDocument(() => journeys.insertOne(invalid), label);
    }
    rejectDocument(() => journeys.updateOne({ _id: original._id }, { $set: { price: "36.00" } }),
      "Invalid update rejected");
    equal(journeys.findOne({ _id: original._id }).price.toString(), "36.00", "Rejected update kept the Decimal128 price");

    equal(ids(search(...airport, ...morning)), [trip], "Morning fixture used by the W41 cache");
    equal(ids(upperBoundaryResults), [], "06:20 departure excluded when it is the upper bound");
    equal(ids(search(...airport, at("06:20"), at("06:21"))), [trip], "Departure included exactly at the lower bound");
    equal(ids(search(...airport, at("07:00"), at("07:01"))), ["LAB05-T-EDGE"], "07:00 departure belongs to the next window");
    equal(ids(search(...airport, at("06:10"), at("06:11"))), [], "Cancelled departure excluded inside the window");
    equal(ids(search(...reverse, ...morning)), ["LAB05-T-E"], "Reverse direction has its own departure");
    equal(ids(search(...central, ...morning)), [trip], "Same trip appears under another destination");
    equal(ids(search("CPH", "STOP-NORREPORT", "STOP-NO-MATCH", ...morning)), [], "Unknown destination is empty");
    equal(ids(search(...airport, morning[1], morning[0])), [], "Reversed time window is empty");
    equal(ids(search("", airport[1], airport[2], ...morning)), [], "Missing city is empty");
    equal(ids(search(...airport, at("06:00", "03"), at("07:00", "03"))), ["LAB05-T-F"], "Next service date has its own departure");

    load(scripts + "search_bug.js");
    equal(dottedMatches.map(row => row._id), ["LAB05:A", "LAB05:B"], "Dotted fields include false positive B");
    equal(elemMatches.map(row => row._id), ["LAB05:A"], "$elemMatch removes false positive B");
    recordAccess(journeys, searchScope, "Embedded city/origin/destination prefilter");
    break;
  }
  case "compare": {
    equal(flat.countDocuments(), 10, "Alternative has one document per fixture departure/stop pair");
    equal(flat.countDocuments({ tripId: trip }), 2, "Alternative still duplicates the same trip across stop pairs");
    for (const [scope, window, label] of [
      [airport, morning, "Morning"],
      [airport, [at("06:00"), at("06:20")], "Exact upper bound"],
      [reverse, morning, "Reversed direction"],
      [airport, [at("05:45"), at("06:21")], "Multi-departure ordering"],
      [central, morning, "Other destination"]
    ]) {
      equal(searchByTrip(...scope, ...window).map(comparisonRow),
        search(...scope, ...window).map(comparisonRow), label + " yields equivalent rows in both models");
    }
    printjson({ embeddedFixture: totalBytes(journeys), flatFixture: totalBytes(flat) });
    recordAccess(flat, {
      cityId: airport[0], fromStopId: airport[1], toStopId: airport[2],
      status: "Scheduled", departureUtc: { $gte: morning[0], $lt: morning[1] }
    }, "Flat scheduled departures filter");
    break;
  }
  case "flat-cancelled":
    equal(flat.countDocuments({ tripId: trip, status: "Cancelled" }), 2, "Flat cancellation updates both copies");
    equal(ids(searchByTrip(...airport, ...morning)), [], "Cancelled flat departure absent from airport search");
    equal(ids(searchByTrip(...central, ...morning)), [], "Cancelled flat departure absent from central search");
    equal(ids(search(...airport, ...morning)), [trip], "Embedded copy stays stale until separately updated");
    break;
  case "cancelled":
    equal(tripCopies().map(row => row.slice(0, 2)), [["LAB05:A", "Cancelled"], ["LAB05:C", "Cancelled"]],
      "Embedded cancellation updates both copies");
    equal(ids(search(...airport, ...morning)), [], "Embedded airport search drops cancelled trip");
    equal(ids(search(...central, ...morning)), [], "Embedded central search drops cancelled trip");
    equal(ids(search(...reverse, ...morning)), ["LAB05-T-E"], "Cancellation preserves unrelated trip");
    break;
  case "moved":
    equal(tripCopies(), ["LAB05:A", "LAB05:C"].map(id =>
      [id, "Scheduled", "2026-10-02T07:05:00.000Z", "2026-10-02T07:25:00.000Z"]),
      "Movement updates departure and arrival in both copies");
    equal(ids(search(...airport, ...morning)), [], "Moved departure leaves original window");
    equal(ids(search(...airport, at("07:01"), at("07:10"))), [trip], "Moved departure appears in later airport search");
    equal(ids(search(...central, at("07:01"), at("07:10"))), [trip], "Moved departure appears in later central search");
    break;
  case "priced":
    equal(journeys.find({ cityId: "CPH", routeId: "LINE-M2" }, { price: 1 }).sort({ _id: 1 })
      .toArray().map(row => [row._id, row.price.toString()]),
      ["LAB05:A", "LAB05:C", "LAB05:E", "LAB05:F"].map(id => [id, "40.00"]),
      "Price update reaches the four CPH/LINE-M2 documents");
    equal(journeys.findOne({ _id: "LAB05:D" }).price.toString(), "36.00", "Same route ID in another city keeps its price");
    equal(journeys.findOne({ _id: "LAB05:B" }).price.toString(), "36.00", "Another route in the same city keeps its price");
    equal(search(...airport, ...morning).map(row => row.price.toString()), ["40.00"], "Search projection returns the new price");
    break;
  case "growth": {
    const sizes = documentSizes();
    printjson({ documentSizes: sizes });
    equal(sizes.map(row => [row._id, row.departures]), [["LAB05:A", 4], ["LAB05:GROWTH", 1000]],
      "Stored BSON measurements cover original and grown documents");
    equal(Number(sizes[1].bytes) > Number(sizes[0].bytes), true, "More embedded departures grow the BSON document");
    break;
  }
  case "reset":
    equal(journeys.countDocuments({ _id: /^LAB05:/ }), 6, "Reset restores only the six fixture documents");
    equal(journeys.countDocuments({ _id: "LAB05:GROWTH" }), 0, "Reset removes the growth document");
    equal(flat.countDocuments(), 0, "Reset removes the alternative fixture copies");
    break;
  default:
    throw new Error("Run verify.ps1 to set the verification stage.");
}
print("PASS stage " + stage);
