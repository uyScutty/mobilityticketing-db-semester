using Microsoft.EntityFrameworkCore;
using MobilityTicketing.Lecture07.Contracts;
using MobilityTicketing.Lecture07.Diagnostics;
using Xunit;

namespace MobilityTicketing.Lecture07.Tests;

[Trait("Category", "Student")]
public class StudentTests : Fixture
{
    [Fact]
    public async Task Bookings_do_not_change_live_or_published_departure_counts()
    {
        Assert.Equal(BookingStatus.Booked, (await App.BookTripAsync("T201", "first")).Status);
        Assert.Equal(BookingStatus.Booked, (await App.BookTripAsync("T201", "second")).Status);

        await using var db = Db();
        Assert.Equal(2, await db.Bookings.CountAsync(b => b.TripId == "T201"));
        AssertRows(Baseline, await App.ReadOverviewAsync(TimeWindow.Morning));

        Assert.Equal(PublishResult.Published, await App.PublishSnapshotAsync("after-booking", TimeWindow.Morning));
        AssertRows(Baseline, (await App.ReadSnapshotAsync("after-booking")).Routes);
    }

    [Fact]
    public async Task A_plan_with_no_routes_keeps_its_header_when_routes_are_added()
    {
        await Sql("delete from lab07.trips; delete from lab07.routes;");
        Assert.Equal(PublishResult.Published, await App.PublishSnapshotAsync("empty", TimeWindow.Morning));
        await Sql("insert into lab07.routes (id, short_name) values ('NEW', 'New Route');");

        var saved = await App.ReadSnapshotAsync("empty");
        Assert.Equal("empty", saved.Id);
        Assert.Equal(TimeWindow.Morning, saved.Window);
        Assert.Equal(Clock.Now.UtcDateTime, saved.PublishedAtUtc);
        Assert.Empty(saved.Routes);
        Assert.Equal("NEW", Assert.Single(await App.ReadOverviewAsync(TimeWindow.Morning)).RouteId);

        var read = await RunLog.ExecuteAsync(Connection, "snapshot", snapshotId: "empty");
        Assert.Equal(1, read.ExecutedReadCommands);
    }

    [Fact]
    public async Task Rename_persists_the_trimmed_name_in_the_route_and_new_plan()
    {
        Assert.Equal(RenameResult.Renamed, await App.RenameRouteAsync("R1", "  City Ring  "));

        await using var db = Db();
        Assert.Equal("City Ring", (await db.Routes.SingleAsync(r => r.Id == "R1")).Name);
        Assert.Equal(PublishResult.Published, await App.PublishSnapshotAsync("after-rename", TimeWindow.Morning));
        var saved = await App.ReadSnapshotAsync("after-rename");
        Assert.Equal("City Ring", Assert.Single(saved.Routes, r => r.RouteId == "R1").RouteName);
    }

    [Fact]
    public async Task Competing_trips_using_one_request_id_commit_only_one_booking()
    {
        var results = await Task.WhenAll(
            App.BookTripAsync("T102", "same-request"),
            App.BookTripAsync("T201", "same-request"));

        var winner = Assert.Single(results, r => r.Status == BookingStatus.Booked);
        var conflict = Assert.Single(results, r => r.Status == BookingStatus.RequestConflict);
        Assert.NotNull(winner.Receipt);
        Assert.Null(conflict.Receipt);

        await using var db = Db();
        var stored = Assert.Single(await db.Bookings.ToListAsync());
        Assert.Equal("same-request", stored.RequestId);
        Assert.Equal(winner.Receipt.TripId, stored.TripId);
    }
}
