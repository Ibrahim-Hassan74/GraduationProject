using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmartMicrobus.Core.DTO.Common;
using SmartMicrobus.Core.Enums;
using SmartMicrobus.Core.ServiceContracts.Common;
using SmartMicrobus.Core.ServiceContracts.Route;
using System.Net.Http.Json;
using Xunit;
using static System.Net.HttpStatusCode;

namespace SmartMicrobus.SqlTests;

public sealed partial class GateTests
{
    private async Task UpdateBus(object change)
    {
        using var response = await Request(_manager, HttpMethod.Put, $"Manager/update-microbus/{_bus}", change);
        Assert.Equal(OK, response.StatusCode);
    }

    private Task AssertNoTripsOrQueue() => Database(async db =>
    {
        Assert.False(await db.Trips.AnyAsync());
        Assert.False(await db.QueueItems.AnyAsync());
        Assert.All(await db.Queues.ToListAsync(), queue => Assert.Equal(1, queue.NextSequence));
    });

    [Fact]
    public async Task ReissuingWhileWaitingRejectsTheOldStickerAndKeepsTheQueueEntry()
    {
        Assert.Equal(OK, await Scan(_manager, Admit));
        var replacement = await Issue();
        Assert.NotEqual(_qr, replacement);
        Assert.Equal(BadRequest, await Scan(_staff, Leave));
        await AssertWaiting();
        Assert.Equal(OK, await Scan(_staff, Leave, replacement));
        Assert.Equal(BadRequest, await Scan(_opposite, Enter));
        await Database(async db => Assert.Equal(TripStatus.Started, (await db.Trips.SingleAsync()).Status));
        Assert.Equal(OK, await Scan(_opposite, Enter, replacement));
        Assert.Equal(OK, await Scan(_opposite, Leave, replacement));
    }

    [Fact]
    public async Task InvalidAndExpiredCodesCannotMutateTheGateEvenAfterWaitingForALock()
    {
        Assert.Equal(BadRequest, await Scan(_manager, Admit, "bad-code"));
        var forged = (_qr[0] == 'A' ? "B" : "A") + _qr[1..];
        Assert.Equal(BadRequest, await Scan(_staff, Enter, forged));
        var expires = _host.Clock.GetUtcNow().UtcDateTime.AddMinutes(1);
        await _host.Run(async services =>
        {
            var qr = services.GetRequiredService<IQrTokenService>();
            var payload = qr.DecryptToken(_qr)!;
            payload.ExpiresAt = expires;
            var shortLived = qr.GenerateToken(payload);
            var db = services.GetRequiredService<SmartMicrobus.Infrastructure.Data.ApplicationDbContext>();
            await db.Microbuses.ExecuteUpdateAsync(set => set.SetProperty(b => b.QrCode, shortLived));
            _qr = shortLived;
        });
        _interceptor.BeforeLock = () =>
        {
            _host.Clock.Advance(TimeSpan.FromMinutes(1));
            return Task.CompletedTask;
        };
        Assert.Equal(BadRequest, await Scan(_staff, Enter));
        Assert.Null(_interceptor.BeforeLock);
        Assert.Equal(BadRequest, await Scan(_manager, Admit));
        await AssertNoTripsOrQueue();
        Assert.Equal(OK, await Scan(_staff, Enter, await Issue()));
    }

    [Fact]
    public async Task DeactivationRevokesTheCodeAcrossReactivationAndSoftDelete()
    {
        await UpdateBus(new { Color = "Green", RouteId = _outbound, PlateNumber = "GATE123" });
        await Database(async db => Assert.Equal(_qr, (await db.Microbuses.SingleAsync()).QrCode));
        await UpdateBus(new { IsActive = false });
        await Database(async db => Assert.Null((await db.Microbuses.SingleAsync()).QrCode));
        using var disabled = await Request(_manager, HttpMethod.Post, "Manager/assign-driver-microbus",
            new { DriverId = _driver, MicrobusId = _bus });
        Assert.Contains(disabled.StatusCode, new[] { BadRequest, Conflict, NotFound });
        Assert.Equal(BadRequest, await Scan(_staff, Enter));
        // Some inactive vehicles may still have their pre-upgrade sticker on file.
        await Database(db => db.Microbuses.ExecuteUpdateAsync(set => set.SetProperty(b => b.QrCode, _qr)));
        await UpdateBus(new { IsActive = true });
        await Database(async db => Assert.Null((await db.Microbuses.SingleAsync()).QrCode));
        Assert.Equal(BadRequest, await Scan(_manager, Admit));
        var replacement = await Issue();
        Assert.NotEqual(_qr, replacement);
        using var deleted = await Request(_manager, HttpMethod.Delete, $"Manager/delete-microbus/{_bus}", new { });
        Assert.Equal(OK, deleted.StatusCode);
        await Database(async db => Assert.Null((await db.Microbuses.SingleAsync()).QrCode));
        Assert.Equal(BadRequest, await Scan(_staff, Enter, replacement));
        await AssertNoTripsOrQueue();
    }

    [Fact]
    public async Task CurrentTokenStillRequiresLiveDriverAndBusEligibility()
    {
        Assert.Equal(OK, await Scan(_staff, Enter));
        await Database(db => db.Microbuses.ExecuteUpdateAsync(set => set.SetProperty(b => b.IsActive, false)));
        Assert.Equal(BadRequest, await Scan(_staff, Leave));
        await Database(db => db.Microbuses.ExecuteUpdateAsync(set => set
            .SetProperty(b => b.IsActive, true).SetProperty(b => b.DriverId, (Guid?)null)));
        Assert.Equal(BadRequest, await Scan(_staff, Leave));
        await Database(db => db.Microbuses.ExecuteUpdateAsync(set => set
            .SetProperty(b => b.DriverId, _driver).SetProperty(b => b.StationId, _destination)));
        Assert.Equal(BadRequest, await Scan(_staff, Leave));
        await Database(db => db.Microbuses.ExecuteUpdateAsync(set => set.SetProperty(b => b.StationId, _origin)));

        await Database(db => db.Users.Where(u => u.Id == _driver)
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.PhoneNumberConfirmed, false)));
        Assert.Equal(BadRequest, await Scan(_staff, Leave));
        var until = _host.Clock.GetUtcNow().AddMinutes(10);
        await Database(db => db.Users.Where(u => u.Id == _driver).ExecuteUpdateAsync(set => set
            .SetProperty(u => u.PhoneNumberConfirmed, true).SetProperty(u => u.LockoutEnd, until)));
        Assert.Equal(BadRequest, await Scan(_staff, Leave));
        await Database(db => db.Users.Where(u => u.Id == _driver).ExecuteUpdateAsync(set => set
            .SetProperty(u => u.LockoutEnd, (DateTimeOffset?)null).SetProperty(u => u.IsDeleted, true)));
        Assert.Equal(BadRequest, await Scan(_staff, Leave));
        await Database(async db =>
        {
            await db.Users.Where(u => u.Id == _driver).ExecuteUpdateAsync(set => set.SetProperty(u => u.IsDeleted, false));
            await db.UserRoles.Where(r => r.UserId == _driver).ExecuteDeleteAsync();
        });
        Assert.Equal(BadRequest, await Scan(_staff, Leave));
        await AssertWaiting();
    }

    [Fact]
    public async Task IssuanceCannotReplaceACodeForAnIneligibleDriver()
    {
        async Task AssertRejected()
        {
            using var response = await Request(_manager, HttpMethod.Post, "Manager/assign-driver-microbus",
                new { DriverId = _driver, MicrobusId = _bus });
            Assert.Contains(response.StatusCode, new[] { BadRequest, NotFound, Conflict, Forbidden });
            await Database(async db => Assert.Equal(_qr, (await db.Microbuses.SingleAsync()).QrCode));
        }

        var until = _host.Clock.GetUtcNow().AddMinutes(10);
        await Database(db => db.Users.Where(u => u.Id == _driver)
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.LockoutEnd, until)));
        await AssertRejected();
        await Database(db => db.Users.Where(u => u.Id == _driver).ExecuteUpdateAsync(set => set
            .SetProperty(u => u.LockoutEnd, (DateTimeOffset?)null).SetProperty(u => u.IsDeleted, true)));
        await AssertRejected();
    }

    private async Task<Guid> AnotherOutboundRoute()
    {
        var station = Guid.NewGuid();
        await Database(async db =>
        {
            db.Stations.Add(TransitScenario.StationAt(station, "New stop"));
            await db.SaveChangesAsync();
        });
        await _host.Run(async services =>
        {
            var routes = services.GetRequiredService<IRoutesService>();
            Assert.True((await routes.AddRouteAsync(_origin, new() { ToStationId = station, Price = 25, DistanceKm = 12 })).Success);
        });
        Guid id = default;
        await Database(async db => id = (await db.Routes.SingleAsync(r => r.ToStationId == station)).Id);
        return id;
    }

    [Fact]
    public async Task RouteAndPlateChangesRequireFreshCodesAndCannotStrandWaitingVehicles()
    {
        var next = await AnotherOutboundRoute();
        await UpdateBus(new { RouteId = next });
        await Database(async db => Assert.Null((await db.Microbuses.SingleAsync()).QrCode));
        Assert.Equal(BadRequest, await Scan(_staff, Enter));
        var rerouted = await Issue();
        await UpdateBus(new { PlateNumber = "NEW123" });
        await Database(async db => Assert.Null((await db.Microbuses.SingleAsync()).QrCode));
        Assert.Equal(BadRequest, await Scan(_staff, Enter, rerouted));
        await AssertNoTripsOrQueue();
        var current = await Issue();
        Assert.Equal(OK, await Scan(_staff, Enter, current));
        using var waiting = await Request(_manager, HttpMethod.Put, $"Manager/update-microbus/{_bus}", new { RouteId = _outbound });
        Assert.Equal(Conflict, waiting.StatusCode);
        Assert.Equal(OK, await Scan(_staff, Leave, current));
        using var moving = await Request(_manager, HttpMethod.Put, $"Manager/update-microbus/{_bus}", new { RouteId = _outbound });
        Assert.Equal(Conflict, moving.StatusCode);
        await Database(async db =>
        {
            var trip = await db.Trips.SingleAsync();
            Assert.Equal(next, trip.RouteId);
            Assert.Equal(300m, trip.TotalAmount);
            Assert.Equal(current, (await db.Microbuses.SingleAsync()).QrCode);
        });
    }

    [Fact]
    public async Task ReplacementRequiresTheExpectedLocalDriverAndNoActiveQueueOrTrip()
    {
        var second = await _host.CreateUser(UserRole.Driver);
        Task<HttpResponseMessage> Assign(Guid driver, Guid? previous) =>
            Request(_manager, HttpMethod.Post, "Manager/assign-driver-microbus",
                new { MicrobusId = _bus, DriverId = driver, ExpectedPreviousDriverId = previous });
        await Database(db => db.Drivers.Where(d => d.Id == second.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(d => d.StationId, _destination)));
        using var foreign = await Assign(second.Id, _driver);
        Assert.Contains(foreign.StatusCode, new[] { Forbidden, NotFound });
        await Database(db => db.Drivers.Where(d => d.Id == second.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(d => d.StationId, _origin)));
        using var implicitSwitch = await Assign(second.Id, null);
        Assert.Contains(implicitSwitch.StatusCode, new[] { BadRequest, Conflict });
        await Database(async db => Assert.Equal(_qr, (await db.Microbuses.SingleAsync()).QrCode));

        using var assigned = await Assign(second.Id, _driver);
        Assert.Equal(OK, assigned.StatusCode);
        var current = (await assigned.Content.ReadFromJsonAsync<ApiResponseWithData<string>>())!.Data!;
        Assert.NotEqual(_qr, current);
        using var stale = await Assign(second.Id, _driver);
        Assert.Equal(Conflict, stale.StatusCode);
        Assert.Equal(BadRequest, await Scan(_staff, Enter));
        Assert.Equal(OK, await Scan(_staff, Enter, current));
        using var waiting = await Assign(_driver, second.Id);
        Assert.Equal(Conflict, waiting.StatusCode);
        Assert.Equal(OK, await Scan(_staff, Leave, current));
        using var moving = await Assign(_driver, second.Id);
        Assert.Equal(Conflict, moving.StatusCode);
        await Database(async db =>
        {
            Assert.Equal(second.Id, (await db.Trips.SingleAsync()).DriverId);
            Assert.Equal(current, (await db.Microbuses.SingleAsync()).QrCode);
        });
    }

    [Fact]
    public async Task ConcurrentReassignmentAndCheckInHaveOnlyOneWinner()
    {
        var next = await _host.CreateUser(UserRole.Driver);
        await Database(db => db.Drivers.Where(d => d.Id == next.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(d => d.StationId, _origin)));

        var results = await TransitScenario.Race(
            () => Scan(_staff, Enter),
            async () =>
            {
                using var response = await Request(_manager, HttpMethod.Post, "Manager/assign-driver-microbus",
                    new { MicrobusId = _bus, DriverId = next.Id, ExpectedPreviousDriverId = _driver });
                return response.StatusCode;
            });

        Assert.Single(results, status => status == OK);
        if (results[0] == OK)
        {
            Assert.Equal(Conflict, results[1]);
            await AssertWaiting();
            Assert.Equal(OK, await Scan(_staff, Leave));
        }
        else
        {
            Assert.Equal(BadRequest, results[0]);
            await AssertNoTripsOrQueue();
            await Database(async db =>
            {
                var vehicle = await db.Microbuses.SingleAsync();
                Assert.Equal(next.Id, vehicle.DriverId);
                Assert.NotNull(vehicle.QrCode);
                Assert.NotEqual(_qr, vehicle.QrCode);
            });
        }
    }
}
