using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmartMicrobus.Core.Domain.Entities;
using SmartMicrobus.Core.Domain.IdentityEntities;
using SmartMicrobus.Core.DTO.Common;
using SmartMicrobus.Core.DTO.Driver;
using SmartMicrobus.Core.DTO.Route;
using SmartMicrobus.Core.DTO.Trip;
using SmartMicrobus.Core.Enums;
using SmartMicrobus.Core.RepositoryContracts;
using SmartMicrobus.Core.ServiceContracts.Manager;
using SmartMicrobus.Core.ServiceContracts.Driver;
using SmartMicrobus.Core.ServiceContracts.Notification;
using SmartMicrobus.Core.ServiceContracts.Route;
using Xunit;

namespace SmartMicrobus.SqlTests;

public sealed partial class TripTests
{
    private static Task<ReviewingManager> CreateReviewer(TransitScenario s, Guid station) =>
        s.Read(async db =>
        {
            var id = Guid.NewGuid();
            var role = await db.Roles.SingleOrDefaultAsync(r => r.Name == "Manager");
            if (role == null)
            {
                role = new ApplicationRole { Id = Guid.NewGuid(), Name = "Manager", NormalizedName = "MANAGER" };
                db.Roles.Add(role);
            }
            db.Managers.Add(new Manager
            {
                Id = id, StationId = station,
                ApplicationUser = new ApplicationUser { Id = id, DisplayName = "Reviewer", PhoneNumberConfirmed = true }
            });
            db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = id, RoleId = role.Id });
            await db.SaveChangesAsync();
            return new ReviewingManager(id, station);
        });

    private static Task<ApiResponse> Review(TransitScenario s, ReviewingManager actor, Guid id,
        TripReviewAction action, int? minutes = null, string reason = "Station log") =>
        s.Run<ITripReviewService, ApiResponse>(r => r.ReviewAsync(actor, id, action, new(reason, minutes)));

    private static Task<ApiResponse> Pending(TransitScenario s, ReviewingManager actor) =>
        s.Run<ITripReviewService, ApiResponse>(r => r.ListAsync(actor, 1));

    private static Task<Trip> ReadTrip(TransitScenario s, Guid id) =>
        s.Read(db => db.Trips.SingleAsync(t => t.Id == id));

    private static Task<TripHistoryResponse> History(TransitScenario s, Guid id) =>
        s.Run<IUnitOfWork, TripHistoryResponse>(u => u.TripRepository.GetDriverTripsAsync(id,
            new DriverHistoryRequest { FromDate = DateTime.UtcNow.AddDays(-2), ToDate = DateTime.UtcNow.AddDays(2) }));

    [Fact]
    public async Task ReviewRequiresCurrentOriginManagerAndReason()
    {
        await using var s = new TransitScenario(server);
        var trip = await Depart(s, Assert.Single(await s.PrepareAsync(1)));
        var actor = await CreateReviewer(s, s.Origin);
        var foreign = await CreateReviewer(s, s.Destination);
        Assert.Equal(404, (await Review(s, actor, trip.Id, TripReviewAction.Cancel)).StatusCode);
        s.Clock.Advance(TimeSpan.FromMinutes(35));
        Assert.Equal(400, (await Review(s, actor, trip.Id, TripReviewAction.Confirm, reason: "  ")).StatusCode);
        Assert.Equal(404, (await Review(s, foreign, trip.Id, TripReviewAction.Confirm)).StatusCode);
        Assert.Empty(Assert.IsType<ApiResponseWithData<List<TripReviewItem>>>(await Pending(s, foreign)).Data!);
        var pending = Assert.IsType<ApiResponseWithData<List<TripReviewItem>>>(await Pending(s, actor));
        Assert.Equal(trip.Id, Assert.Single(pending.Data!).TripId);

        var snapshot = await s.Run<ITripReviewRepository, Trip?>(r => r.FindAsync(actor, trip.Id, s.Clock.GetUtcNow()));
        await s.Read(db => db.Managers.Where(m => m.Id == actor.UserId)
            .ExecuteUpdateAsync(set => set.SetProperty(m => m.StationId, s.Destination)));
        Assert.False(await s.Run<ITripReviewRepository, bool>(r => r.TryReviewAsync(actor, snapshot!,
            TripReviewAction.Cancel, new("Stale"), s.Clock.GetUtcNow())));
        Assert.Equal(403, (await Pending(s, actor)).StatusCode);
        Assert.Equal(403, (await Review(s, actor, trip.Id, TripReviewAction.Cancel)).StatusCode);
        Assert.Equal(TripStatus.Started, (await ReadTrip(s, trip.Id)).Status);
        await s.Read(db => db.Managers.Where(m => m.Id == actor.UserId)
            .ExecuteUpdateAsync(set => set.SetProperty(m => m.StationId, s.Origin)));
        await s.Read(db => db.UserRoles.Where(ur => ur.UserId == actor.UserId).ExecuteDeleteAsync());
        Assert.Equal(403, (await Review(s, actor, trip.Id, TripReviewAction.Confirm)).StatusCode);
    }

    [Fact]
    public async Task ReviewAllowsOneBoundedExtensionAndKeepsBothAuditRecords()
    {
        await using var s = new TransitScenario(server);
        var trip = await Depart(s, Assert.Single(await s.PrepareAsync(1)));
        var actor = await CreateReviewer(s, s.Origin);
        var second = await CreateReviewer(s, s.Origin);
        s.Clock.Advance(TimeSpan.FromMinutes(35));
        foreach (int? invalid in new int?[] { null, 0, -1, 121 })
            Assert.Equal(400, (await Review(s, actor, trip.Id, TripReviewAction.Extend, invalid)).StatusCode);
        var results = await TransitScenario.Race(
            () => Review(s, actor, trip.Id, TripReviewAction.Extend, 120, "Delay"),
            () => Review(s, second, trip.Id, TripReviewAction.Extend, 120, "Delay"));
        Assert.Single(results, r => r.Success);
        Assert.Single(results, r => r.StatusCode == 409);
        var extended = await ReadTrip(s, trip.Id);
        Assert.Equal(results[0].Success ? actor.UserId : second.UserId, extended.ExtendedBy);
        Assert.Equal(s.Clock.GetUtcNow(), extended.ExtendedAt);
        Assert.Equal(120, extended.ExtensionMinutes);
        Assert.Equal(trip.ExpiresAt!.Value.AddHours(2), extended.ExpiresAt);

        s.Clock.Advance(trip.ExpiresAt.Value - s.Clock.GetUtcNow());
        await Task.WhenAll(Reconcile(s), Timer(s, trip.Id));
        Assert.Equal(TripStatus.Started, (await ReadTrip(s, trip.Id)).Status);
        Assert.True((await Review(s, actor, trip.Id, TripReviewAction.Cancel)).Success);
        s.Clock.Advance(TimeSpan.FromHours(3));
        await Reconcile(s);
        var cancelled = await ReadTrip(s, trip.Id);
        Assert.Equal(TripStatus.Cancelled, cancelled.Status);
        Assert.Equal("ManagerCancelled", cancelled.CompletionReason);
        Assert.Equal("Delay", cancelled.ExtensionReason);
        Assert.Equal("Station log", cancelled.ReviewReason);
        Assert.Equal(actor.UserId, cancelled.ReviewedBy);
        Assert.Equal(cancelled.EndedAt, cancelled.ReviewedAt);
        Assert.Empty((await History(s, trip.DriverId)).Trips);
        Assert.Single(s.Events.ClearedEtas);
    }

    [Fact]
    public async Task ExpiryAlertsOnceReleasesBusAndDefersEarningsUntilConfirmed()
    {
        await using var s = new TransitScenario(server);
        var bus = Assert.Single(await s.PrepareAsync(1));
        var trip = await Depart(s, bus);
        var actor = await CreateReviewer(s, s.Origin);
        Assert.Equal(trip.StartedAt.AddMinutes(150), trip.ExpiresAt);
        async Task Sweep() => await Task.WhenAll(Reconcile(s), Timer(s, trip.Id), Reconcile(s));
        s.Clock.Advance(TimeSpan.FromMinutes(30));
        await Sweep();
        Assert.Equal("Overdue", Assert.Single(s.Events.Alerts).Stage);
        s.Clock.Advance(TimeSpan.FromMinutes(29));
        await Reconcile(s);
        Assert.Single(s.Events.Alerts);
        s.Clock.Advance(TimeSpan.FromMinutes(1));
        await Sweep();
        Assert.Equal(s.Clock.GetUtcNow(), (await ReadTrip(s, trip.Id)).ReminderSentAt);
        s.Clock.Advance(TimeSpan.FromMinutes(90));
        Assert.Equal(409, (await Review(s, actor, trip.Id, TripReviewAction.Extend, 1)).StatusCode);
        await Sweep();
        var expired = await ReadTrip(s, trip.Id);
        Assert.Equal(TripStatus.Expired, expired.Status);
        Assert.Equal(trip.ExpiresAt, expired.EndedAt);
        Assert.Equal("Timeout", expired.CompletionReason);
        Assert.Equal(new[] { "Overdue", "Reminder", "Expired" }, s.Events.Alerts.Select(a => a.Stage));
        Assert.All(s.Events.Alerts, a => Assert.Equal((trip.DriverId, trip.Id, trip.ExpiresAt!.Value),
            (a.Driver, a.Trip, a.ExpiresAt)));
        Assert.Single(s.Events.ClearedEtas);
        Assert.Empty((await History(s, trip.DriverId)).Trips);
        var stats = await s.Run<IUnitOfWork, int>(async u =>
            (await u.StationRepository.GetDashboardStatsAsync(s.Origin)).CompletedTripsToday);
        Assert.Equal(0, stats);
        Assert.False((await Manual(s, trip.DriverId)).Success);
        var next = await Depart(s, bus);
        await Timer(s, trip.Id);
        Assert.True((await Review(s, actor, trip.Id, TripReviewAction.Confirm)).Success);
        Assert.False((await Review(s, actor, trip.Id, TripReviewAction.Cancel)).Success);
        var confirmed = await ReadTrip(s, trip.Id);
        Assert.Equal(TripStatus.Completed, confirmed.Status);
        Assert.Equal(expired.EndedAt, confirmed.EndedAt);
        Assert.Equal("ConfirmedAfterTimeout", confirmed.CompletionReason);
        Assert.Equal(s.Clock.GetUtcNow(), confirmed.ReviewedAt);
        var history = await History(s, trip.DriverId);
        Assert.Equal(trip.TotalAmount, history.TotalAmount);
        Assert.Equal(trip.Id, Assert.Single(history.Trips).Id);
        Assert.Equal(TripStatus.Started, (await ReadTrip(s, next.Id)).Status);
        Assert.Single(s.Events.ClearedEtas);
    }

    [Fact]
    public async Task ExpiryBackfillsKnownDeadlinesAndRecoversAfterDowntime()
    {
        await using var s = new TransitScenario(server);
        var bus = Assert.Single(await s.PrepareAsync(1));
        await s.Read(db => db.Routes.Where(r => r.Id == bus.RouteId)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.DistanceKm, 90d)));
        var trip = await Depart(s, bus);
        Assert.Equal(trip.StartedAt.AddHours(6), trip.ExpiresAt);
        const string t6 = "20261229180942_TripSpecificDeadlines";
        await s.Read(async db =>
        {
            await TransitScenario.ClearFixtureOwners(db);
            await db.Database.MigrateAsync(t6);
            await db.Database.MigrateAsync();
            return 0;
        });
        Assert.Equal(trip.ExpiresAt, (await ReadTrip(s, trip.Id)).ExpiresAt);
        s.Clock.Advance(TimeSpan.FromHours(8));
        await Task.WhenAll(Reconcile(s), Timer(s, trip.Id));
        Assert.Equal("Expired", Assert.Single(s.Events.Alerts).Stage);
        Assert.Equal(TripStatus.Expired, (await ReadTrip(s, trip.Id)).Status);
        await s.Read(async db =>
        {
            var error = await Assert.ThrowsAsync<SqlException>(() => db.Database.MigrateAsync(t6));
            Assert.Equal(51010, error.Number);
            return 0;
        });
    }

    [Fact]
    public async Task ExpiryDiscardsInFlightGpsAndPreservesTheNextTrip()
    {
        var gps = new DelayedRouting();
        await using var s = new TransitScenario(server, services =>
        {
            services.AddSingleton<IOsrmRouteService>(gps);
            services.AddSingleton<ILocationBroadcastService>(gps);
        });
        var bus = Assert.Single(await s.PrepareAsync(1));
        var first = await Depart(s, bus);
        Task<ApiResponse> Locate() => s.Run<ILocationTrackingService, ApiResponse>(
            service => service.UpdateDriverLocationAsync(first.DriverId, 30, 31));
        var oldLocation = Locate();
        await gps.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        s.Clock.Advance(TimeSpan.FromHours(3));
        await Reconcile(s);
        Assert.Equal(first.Id, Assert.Single(s.Events.ClearedEtas));
        var next = await Depart(s, bus);
        gps.Resume.TrySetResult();
        Assert.Equal(404, (await oldLocation).StatusCode);
        Assert.Empty(s.Events.UpdatedEtas);
        Assert.Equal(0, gps.Broadcasts);
        Assert.True((await Locate()).Success);
        Assert.Equal(next.Id, Assert.Single(s.Events.UpdatedEtas));
        Assert.Equal(1, gps.Broadcasts);
    }

    private sealed class DelayedRouting : IOsrmRouteService, ILocationBroadcastService
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Broadcasts { get; private set; }

        public async Task<RouteResult> GetRouteAsync(RouteRequest request)
        {
            Started.TrySetResult();
            await Resume.Task.WaitAsync(TimeSpan.FromSeconds(30));
            return new RouteResult { Duration = 10, Coordinates = [] };
        }

        public Task BroadcastDriverLocationAsync(Guid driverId, RouteResultDTO routeResult, Guid origin, Guid destination)
        {
            Broadcasts++;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task ExpiryStillReleasesEveryBusDuringSignalROutage()
    {
        await using var s = new TransitScenario(server);
        var buses = await s.PrepareAsync(2);
        foreach (var bus in buses)
        {
            Assert.True((await s.Enter(bus)).Success);
            Assert.True((await s.Depart(bus)).Success);
        }
        s.Events.RejectAlerts = true;
        s.Clock.Advance(TimeSpan.FromHours(3));
        await Reconcile(s);
        await Reconcile(s);
        Assert.Equal(2, await s.Read(db => db.Trips.CountAsync(t => t.Status == TripStatus.Expired)));
        Assert.Equal(2, s.Events.ClearedEtas.Distinct().Count());
        Assert.Equal(2, s.Events.ClearedEtas.Count);
    }

    [Fact]
    public async Task ExpiryAndManualCompletionHaveOneWinner()
    {
        await using var s = new TransitScenario(server);
        var trip = await Depart(s, Assert.Single(await s.PrepareAsync(1)));
        s.Clock.Advance(TimeSpan.FromHours(3));
        var manual = Manual(s, trip.DriverId);
        await Task.WhenAll(manual, Timer(s, trip.Id), Reconcile(s));
        var result = await ReadTrip(s, trip.Id);
        Assert.Equal((await manual).Success ? TripStatus.Completed : TripStatus.Expired, result.Status);
        Assert.Equal((await manual).Success ? "Manual" : "Timeout", result.CompletionReason);
        Assert.Single(s.Events.ClearedEtas);
        Assert.Equal((await manual).Success ? 0 : 1, s.Events.Alerts.Count);
    }
}
