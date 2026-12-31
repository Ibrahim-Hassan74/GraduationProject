using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using SmartMicrobus.Core.Domain.Entities;
using SmartMicrobus.Core.DTO.Common;
using SmartMicrobus.Core.DTO.Driver;
using SmartMicrobus.Core.Enums;
using SmartMicrobus.Core.ServiceContracts.Driver;
using Xunit;

namespace SmartMicrobus.SqlTests;

[Collection(nameof(SqlServerFixture))]
public sealed partial class TripTests(SqlServerFixture server)
{
    private static async Task<Trip> Depart(TransitScenario s, Microbus bus)
    {
        Assert.True((await s.Enter(bus)).Success);
        Assert.True((await s.Depart(bus)).Success);
        return await s.Read(db => db.Trips.SingleAsync(t => t.Status == TripStatus.Started));
    }

    private static Task<ApiResponse> Manual(TransitScenario s, Guid driver) =>
        s.Run<ITripService, ApiResponse>(service => service.EndCurrentTripForDriverAsync(driver));

    private static Task<bool> Timer(TransitScenario s, Guid trip) =>
        s.Run<ITripService, bool>(async service =>
        {
            await service.MarkTripOverdueIfStartedAsync(trip);
            return true;
        });

    private static Task<bool> Reconcile(TransitScenario s) =>
        s.Run<ITripService, bool>(async service =>
        {
            await service.ReconcileTripSchedulesAsync();
            return true;
        });

    [Fact]
    public async Task OutboundTimerAndLegacyReplayCannotFinishReturnTrip()
    {
        await using var s = new TransitScenario(server);
        var bus = Assert.Single(await s.PrepareAsync(1));
        var outbound = await Depart(s, bus);
        var scheduled = Assert.Single(s.Events.Scheduled);
        Assert.Equal(nameof(ITripService.MarkTripOverdueIfStartedAsync), scheduled.Method.Name);
        Assert.Equal(outbound.Id, Assert.Single(scheduled.Args));
        Assert.Equal(s.Clock.GetUtcNow().AddMinutes(30), outbound.ExpectedEndAt);
        Assert.False(string.IsNullOrWhiteSpace(outbound.ScheduledJobId));
        Assert.True((await s.Enter(bus, s.Destination)).Success);
        Assert.True((await s.Depart(bus, s.Destination)).Success);
        var trips = await s.Read(db => db.Trips.ToListAsync());
        var ended = trips.Single(t => t.Id == outbound.Id);
        var returning = trips.Single(t => t.Id != outbound.Id);
        Assert.Equal(TripStatus.Completed, ended.Status);
        Assert.Equal("Arrival", ended.CompletionReason);
        Assert.Equal(17 * bus.PassengerCount, returning.TotalAmount);
        Assert.NotEqual(outbound.RouteId, returning.RouteId);
        Assert.Equal(s.Destination, returning.StationId);
        s.Clock.Advance(TimeSpan.FromHours(1));
        await Timer(s, outbound.Id);
        await s.Run<ITripService, ApiResponse>(service => service.EndTripAsync(outbound.DriverId));
        Assert.False((await Manual(s, Guid.NewGuid())).Success);
        var untouched = await s.Read(db => db.Trips.SingleAsync(t => t.Id == returning.Id));
        Assert.Equal(TripStatus.Started, untouched.Status);
        Assert.Null(untouched.EndedAt);
        Assert.Null(untouched.OverdueAt);
        Assert.Single(s.Events.ClearedEtas);
        Assert.True((await Manual(s, returning.DriverId)).Success);
        var completed = await s.Read(db => db.Trips.SingleAsync(t => t.Id == returning.Id));
        Assert.Equal("Manual", completed.CompletionReason);
        Assert.NotNull(completed.EndedAt);
    }

    [Theory]
    [InlineData(true, 51106)]
    [InlineData(false, 51107)]
    public async Task MigrationStopsOnConflictingStartedTripsAndPreservesUnknownDeadlines(bool sameDriver, int expectedError)
    {
        await using var s = new TransitScenario(server);
        var buses = await s.PrepareAsync(2);
        var trip = await Depart(s, buses[0]);
        var otherDriver = sameDriver ? trip.DriverId : buses[1].DriverId!.Value;
        var otherBus = sameDriver ? buses[1].Id : trip.MicrobusId;
        const string previous = "20261229123303_DirectedQueuesAndActiveMembership";
        await s.Read(async db =>
        {
            await TransitScenario.ClearFixtureOwners(db);
            await db.Database.MigrateAsync(previous);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.Trips (Id, DriverId, MicrobusId, StationId, RouteId, StartedAt,
                    PassengerCount, DistanceKm, TotalAmount, Status)
                VALUES (NEWID(), {otherDriver}, {otherBus}, {trip.StationId}, {trip.RouteId},
                    {trip.StartedAt}, 12, 15, 144, 1)
                """);
            var error = await Assert.ThrowsAsync<SqlException>(() => db.Database.MigrateAsync());
            Assert.Equal(expectedError, error.Number);
            Assert.Equal(previous, (await db.Database.GetAppliedMigrationsAsync()).Last());
            Assert.Equal(2, await db.Trips.CountAsync());
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.Trips SET Status=3 WHERE Id<>{trip.Id}");
            await db.Database.MigrateAsync();
            return 0;
        });
        s.Events.Scheduled.Clear();
        // Upgraded rows get a bounded review window without inventing an ETA.
        var cutoff = await s.Read(db => db.Trips.Where(t => t.Id == trip.Id).Select(t => t.ExpiresAt).SingleAsync());
        Assert.NotNull(cutoff);
        s.Clock.Advance(cutoff.Value - s.Clock.GetUtcNow() - TimeSpan.FromMinutes(1));
        await Reconcile(s);
        await Timer(s, trip.Id);
        var legacy = await s.Read(db => db.Trips.SingleAsync(t => t.Id == trip.Id));
        Assert.Null(legacy.ExpectedEndAt);
        Assert.Null(legacy.OverdueAt);
        Assert.Equal(TripStatus.Started, legacy.Status);
        Assert.Empty(s.Events.Scheduled);
        if (sameDriver)
            Assert.True((await Manual(s, trip.DriverId)).Success);
        else
        {
            s.Clock.Advance(TimeSpan.FromMinutes(1));
            await Reconcile(s);
            Assert.Equal(TripStatus.Expired, await s.Read(db => db.Trips
                .Where(t => t.Id == trip.Id).Select(t => t.Status).SingleAsync()));
        }
    }

    [Fact]
    public async Task ArrivalWithoutAnOutboundRouteLeavesTripOpenForManualCompletion()
    {
        await using var s = new TransitScenario(server);
        var bus = Assert.Single(await s.PrepareAsync(1, reverse: false));
        var trip = await Depart(s, bus);
        Assert.False((await s.Enter(bus, s.Destination)).Success);
        Assert.Empty(s.Events.ClearedEtas);
        Assert.Single(s.Events.Added);
        Assert.True((await Manual(s, trip.DriverId)).Success);
        Assert.Single(s.Events.ClearedEtas);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConflictingStartedTripCannotConsumeAWaitingEntry(bool sameDriver)
    {
        await using var s = new TransitScenario(server);
        var buses = await s.PrepareAsync(2);
        Assert.True((await s.Enter(buses[0])).Success);
        await s.Read(async db =>
        {
            db.Trips.Add(new Trip
            {
                DriverId = buses[sameDriver ? 0 : 1].DriverId!.Value,
                MicrobusId = buses[sameDriver ? 1 : 0].Id,
                RouteId = buses[0].RouteId, StationId = s.Origin,
                StartedAt = s.Clock.GetUtcNow(), Status = TripStatus.Started
            });
            return await db.SaveChangesAsync();
        });
        Assert.Equal(409, (await s.Depart(buses[0])).StatusCode);
        Assert.Null((await s.Read(db => db.QueueItems.SingleAsync())).LeftAt);
        Assert.Equal(1, await s.Read(db => db.Trips.CountAsync()));
        Assert.Empty(s.Events.Removed);
        Assert.Empty(s.Events.Scheduled);
    }

    [Fact]
    public async Task OnlyMatchingArrivalCanCompleteAndEnqueue()
    {
        await using var s = new TransitScenario(server);
        var buses = await s.PrepareAsync(2);
        var trip = await Depart(s, buses[0]);
        Assert.False((await s.Enter(buses[0], s.Origin)).Success);
        Assert.False((await s.Enter(buses[1], s.Destination, trip.DriverId)).Success);
        Assert.False((await s.Enter(buses[0], s.Destination, buses[1].DriverId)).Success);
        Assert.Single(s.Events.Added);
        Assert.Empty(s.Events.ClearedEtas);
        Assert.Equal(1, await s.Read(db => db.QueueItems.CountAsync()));
        Assert.Equal(TripStatus.Started, await s.Read(db => db.Trips.Select(t => t.Status).SingleAsync()));

        await s.Read(db => db.Database.ExecuteSqlRawAsync(
            "CREATE TRIGGER RejectArrival ON dbo.QueueItems AFTER INSERT AS THROW 51000, 'rollback arrival', 1;"));
        await Assert.ThrowsAsync<DbUpdateException>(() => s.Enter(buses[0], s.Destination));
        var open = await s.Read(db => db.Trips.SingleAsync());
        Assert.Equal(TripStatus.Started, open.Status);
        Assert.Null(open.EndedAt);
        Assert.Null(open.CompletionReason);
        Assert.Empty(s.Events.ClearedEtas);
        Assert.Single(s.Events.Added);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReconciliationRecoversFromEnqueueOrReferenceWriteFailure(bool failReferenceWrite)
    {
        await using var s = new TransitScenario(server);
        var bus = Assert.Single(await s.PrepareAsync(1));
        if (failReferenceWrite)
            await s.Read(db => db.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER RejectJobReference ON dbo.Trips AFTER UPDATE AS IF UPDATE(ScheduledJobId) THROW 51000, 'reference failed', 1;"));
        else
            s.Events.RejectSchedule = true;

        var trip = await Depart(s, bus);
        Assert.Null(trip.ScheduledJobId);
        Assert.NotNull(trip.ExpectedEndAt);
        Assert.Single(s.Events.Removed);
        s.Events.RejectSchedule = false;
        if (failReferenceWrite)
            await s.Read(db => db.Database.ExecuteSqlRawAsync("DROP TRIGGER dbo.RejectJobReference"));
        await Reconcile(s);
        await Reconcile(s);
        Assert.Equal(failReferenceWrite ? 2 : 1, s.Events.Scheduled.Count);
        Assert.All(s.Events.Scheduled, job => Assert.Equal(trip.Id, Assert.Single(job.Args)));
        await Timer(s, trip.Id);
        var pending = await s.Read(db => db.Trips.SingleAsync());
        Assert.False(string.IsNullOrWhiteSpace(pending.ScheduledJobId));
        Assert.Null(pending.OverdueAt);

        // The saved job may have disappeared. Reconciliation must still notice the deadline.
        s.Clock.Advance(TimeSpan.FromMinutes(31));
        await Reconcile(s);
        var flagged = await s.Read(db => db.Trips.SingleAsync());
        Assert.Equal(s.Clock.GetUtcNow(), flagged.OverdueAt);
        s.Clock.Advance(TimeSpan.FromMinutes(5));
        await Task.WhenAll(Timer(s, trip.Id), Timer(s, trip.Id), Reconcile(s));
        var overdue = await s.Read(db => db.Trips.SingleAsync());
        Assert.Equal(flagged.OverdueAt, overdue.OverdueAt);
        Assert.Equal(TripStatus.Started, overdue.Status);
        Assert.Null(overdue.EndedAt);
        Assert.Null(overdue.CompletionReason);
        Assert.Empty(s.Events.ClearedEtas);
        var history = await s.Read(db => new SmartMicrobus.Infrastructure.Repository.TripRepository(db)
            .GetDriverTripsAsync(trip.DriverId, new DriverHistoryRequest
            {
                FromDate = trip.StartedAt.UtcDateTime.AddDays(-1),
                ToDate = trip.StartedAt.UtcDateTime.AddDays(1)
            }));
        Assert.Empty(history.Trips);
        Assert.Equal(0m, history.TotalAmount);
    }

    [Fact]
    public async Task ArrivalManualCloseAndTimerCompleteOnce()
    {
        await using var s = new TransitScenario(server);
        var bus = Assert.Single(await s.PrepareAsync(1));
        var trip = await Depart(s, bus);
        s.Clock.Advance(TimeSpan.FromHours(1));
        var results = await TransitScenario.Race(
            () => Manual(s, trip.DriverId), () => Manual(s, trip.DriverId),
            () => s.Enter(bus, s.Destination),
            async () => new ApiResponse { Success = await Timer(s, trip.Id) });
        var final = await s.Read(db => db.Trips.SingleAsync());
        Assert.Equal(TripStatus.Completed, final.Status);
        Assert.NotNull(final.EndedAt);
        Assert.Contains(final.CompletionReason, new[] { "Arrival", "Manual" });
        Assert.Equal(final.CompletionReason == "Manual" ? 1 : 0, results.Take(2).Count(r => r.Success));
        Assert.Equal(results[2].Success ? 1 : 0, await s.Read(db => db.QueueItems.CountAsync(q => q.LeftAt == null)));
        Assert.Single(s.Events.ClearedEtas);
        await Timer(s, trip.Id);
        Assert.False((await Manual(s, trip.DriverId)).Success);
        Assert.Single(s.Events.ClearedEtas);
    }
}
