using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data.Common;
using SmartMicrobus.Core.Domain.Entities;
using SmartMicrobus.Core.DTO.Common;
using SmartMicrobus.Core.Enums;
using SmartMicrobus.Core.ServiceContracts.Common;
using SmartMicrobus.Core.ServiceContracts.Staff;
using SmartMicrobus.Core.ServiceContracts.Route;
using SmartMicrobus.Infrastructure.Data;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Xunit;
using static System.Net.HttpStatusCode;

namespace SmartMicrobus.SqlTests;

[Collection(nameof(SqlServerFixture))]
public sealed partial class GateTests : IAsyncLifetime
{
    private readonly QueueLockInterceptor _interceptor = new();
    private readonly AuthHost _host;

    public GateTests(SqlServerFixture server) => _host = new AuthHost(server, _interceptor);

    private sealed class QueueLockInterceptor : DbCommandInterceptor
    {
        public Func<Task>? BeforeLock;
        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("[Queues] WITH (UPDLOCK", StringComparison.Ordinal) &&
                Interlocked.Exchange(ref BeforeLock, null) is { } action)
                await action();
            return result;
        }
    }
    private ApiSuccessResponse _manager = null!, _staff = null!, _opposite = null!;
    private Guid _origin, _destination, _outbound, _reverse, _bus, _driver;
    private string _qr = null!;

    public async Task InitializeAsync()
    {
        await _host.StartAsync();
        var manager = await _host.CreateUser(UserRole.Manager);
        var staff = await _host.CreateUser(UserRole.Staff);
        var other = await _host.CreateUser(UserRole.Staff);
        var driver = await _host.CreateUser(UserRole.Driver);
        _driver = driver.Id;
        await Database(async db =>
        {
            _origin = (await db.Managers.SingleAsync()).StationId;
            _destination = (await db.Staff.SingleAsync(s => s.UserId == other.Id)).StationId;
            (await db.Staff.SingleAsync(s => s.UserId == staff.Id)).StationId = _origin;
            (await db.Drivers.SingleAsync()).StationId = _origin;
            await db.SaveChangesAsync();
        });
        _manager = await _host.Login(manager);
        _staff = await _host.Login(staff);
        _opposite = await _host.Login(other);

        await _host.Run(async services =>
        {
            var routes = services.GetRequiredService<IRoutesService>();
            Assert.True((await routes.AddRouteAsync(_origin, new() { ToStationId = _destination, Price = 12, DistanceKm = 15 })).Success);
            Assert.True((await routes.AddRouteAsync(_destination, new() { ToStationId = _origin, Price = 17, DistanceKm = 16 })).Success);
        });
        await Database(async db =>
        {
            _outbound = (await db.Routes.SingleAsync(r => r.FromStationId == _origin)).Id;
            _reverse = (await db.Routes.SingleAsync(r => r.FromStationId == _destination)).Id;
            _bus = Guid.NewGuid();
            db.Microbuses.Add(new Microbus
            {
                Id = _bus, StationId = _origin, RouteId = _outbound, PlateNumber = "GATE123",
                Model = "Test", Color = "Blue", PassengerCount = 12
            });
            await db.SaveChangesAsync();
        });
        _qr = await Issue();
    }

    public Task DisposeAsync() => _host.DisposeAsync().AsTask();

    private Task Database(Func<ApplicationDbContext, Task> action) =>
        _host.Run(services => action(services.GetRequiredService<ApplicationDbContext>()));

    private async Task<HttpResponseMessage> Request(ApiSuccessResponse actor, HttpMethod method, string path, object body)
    {
        using var request = new HttpRequestMessage(method, "/api/v1/" + path) { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", actor.Token);
        return await _host.Client.SendAsync(request);
    }

    private async Task<string> Issue()
    {
        using var response = await Request(_manager, HttpMethod.Post, "Manager/assign-driver-microbus",
            new { DriverId = _driver, MicrobusId = _bus });
        Assert.Equal(OK, response.StatusCode);
        var token = (await response.Content.ReadFromJsonAsync<ApiResponseWithData<string>>())!.Data;
        Assert.False(string.IsNullOrWhiteSpace(token));
        return token;
    }

    private async Task<HttpStatusCode> Scan(ApiSuccessResponse actor, string path, string? code = null)
    {
        // An untrusted station field must never change the acting gate.
        using var response = await Request(actor, HttpMethod.Post, path, new { QrCode = code ?? _qr, StationId = _origin });
        return response.StatusCode;
    }

    private const string Enter = "Staff/check-in", Leave = "Staff/check-out", Admit = "Manager/check-in";

    private Task AssertWaiting() => Database(async db =>
    {
        var entry = await db.QueueItems.Include(q => q.Queue).SingleAsync();
        Assert.Equal(_bus, entry.MicrobusId);
        Assert.Equal(_driver, entry.DriverId);
        Assert.Equal(_origin, entry.Queue.StationId);
        Assert.Equal(_outbound, entry.Queue.RouteId);
        Assert.Null(entry.LeftAt);
        Assert.Equal(QueueStatus.Waiting, entry.Status);
        Assert.False(await db.Trips.AnyAsync());
    });

    [Fact]
    public async Task CheckOutRequiresLocalStaffAndConsumesTheEntryExactlyOnce()
    {
        Assert.Equal(OK, await Scan(_manager, Admit));
        Assert.Equal(Forbidden, await Scan(_manager, Leave));
        Assert.Contains(await Scan(_opposite, Leave), new[] { Forbidden, BadRequest, NotFound });
        await AssertWaiting();
        var race = await TransitScenario.Race(() => Scan(_staff, Leave), () => Scan(_staff, Leave));
        Assert.Single(race, status => status == OK);
        Assert.Single(race, status => status is BadRequest or Conflict or NotFound);
        await Database(async db =>
        {
            var trip = await db.Trips.SingleAsync();
            Assert.Equal(_origin, trip.StationId);
            Assert.Equal(_outbound, trip.RouteId);
            Assert.Equal(TripStatus.Started, trip.Status);
            Assert.Equal(144m, trip.TotalAmount);
            Assert.NotNull(trip.ExpectedEndAt);
            var entry = await db.QueueItems.SingleAsync();
            Assert.Equal(QueueStatus.InTrip, entry.Status);
            Assert.NotNull(entry.LeftAt);
        });
        Assert.Equal(Conflict, await Scan(_manager, Admit));
        Assert.Equal(OK, await Scan(_opposite, Enter));
        Assert.Equal(OK, await Scan(_opposite, Leave));
        await Database(async db =>
        {
            var first = await db.Trips.SingleAsync(t => t.RouteId == _outbound);
            Assert.Equal(TripStatus.Completed, first.Status);
            Assert.Equal("Arrival", first.CompletionReason);
            var second = await db.Trips.SingleAsync(t => t.RouteId == _reverse);
            Assert.Equal(_destination, second.StationId);
            Assert.Equal(204m, second.TotalAmount);
        });
    }

    [Fact]
    public async Task DeactivatedStaffCannotConsumeOrCreateEntriesEvenWithAnEarlierPrincipal()
    {
        Assert.Equal(OK, await Scan(_staff, Enter));
        // Revoke on another connection after the JWT was accepted and before the queue lock.
        _interceptor.BeforeLock = () => Database(db => db.Staff.Where(s => s.StationId == _origin)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.IsActive, false)));
        Assert.Equal(Unauthorized, await Scan(_staff, Leave));
        Assert.Null(_interceptor.BeforeLock);
        Assert.Equal(Unauthorized, await Scan(_staff, Enter));
        await _host.Run(async services =>
        {
            var actor = services.GetRequiredService<IJwtService>().GetPrincipalFromJwtToken(_staff.Token)!;
            var gates = services.GetRequiredService<IStaffService>();
            Assert.Equal(401, (await gates.CheckOutAtGateAsync(_qr, actor)).StatusCode);
        });
        await AssertWaiting();
    }

    [Fact]
    public async Task WrongOutboundDirectionCannotConsumeTheEntry()
    {
        Assert.Equal(OK, await Scan(_staff, Enter));
        await Database(db => db.Queues.Where(q => q.RouteId == _outbound)
            .ExecuteUpdateAsync(set => set.SetProperty(q => q.StationId, _destination)));
        Assert.Contains(await Scan(_opposite, Leave), new[] { Forbidden, BadRequest, NotFound, Conflict });
        await Database(async db =>
        {
            Assert.Null((await db.QueueItems.SingleAsync()).LeftAt);
            Assert.False(await db.Trips.AnyAsync());
        });
    }

    [Fact]
    public async Task ArrivalFromAnUnrelatedOriginCannotCloseTheTrip()
    {
        var third = Guid.NewGuid();
        await Database(async db =>
        {
            db.Stations.Add(TransitScenario.StationAt(third, "Another station"));
            await db.SaveChangesAsync();
        });
        await _host.Run(async services =>
        {
            var routes = services.GetRequiredService<IRoutesService>();
            Assert.True((await routes.AddRouteAsync(third, new() { ToStationId = _origin, Price = 8, DistanceKm = 9 })).Success);
        });
        await Database(async db =>
        {
            var unrelated = await db.Routes.SingleAsync(r => r.FromStationId == third);
            db.Trips.Add(new Trip
            {
                Id = Guid.NewGuid(), MicrobusId = _bus, DriverId = _driver, RouteId = unrelated.Id,
                StationId = third, StartedAt = _host.Clock.GetUtcNow(), Status = TripStatus.Started
            });
            await db.SaveChangesAsync();
        });

        Assert.Equal(Conflict, await Scan(_staff, Enter));
        await Database(async db =>
        {
            Assert.Equal(TripStatus.Started, (await db.Trips.SingleAsync()).Status);
            Assert.False(await db.QueueItems.AnyAsync());
        });
    }

    [Fact]
    public async Task SkippedOrAlreadyRemovedEntriesCannotStartTrips()
    {
        Assert.Equal(OK, await Scan(_staff, Enter));
        await Database(db => db.QueueItems.ExecuteUpdateAsync(set => set.SetProperty(q => q.Status, QueueStatus.Skipped)));
        Assert.Contains(await Scan(_staff, Leave), new[] { BadRequest, NotFound, Conflict });
        var left = _host.Clock.GetUtcNow();
        await Database(db => db.QueueItems.ExecuteUpdateAsync(set => set
            .SetProperty(q => q.Status, QueueStatus.Waiting).SetProperty(q => q.LeftAt, left)));
        Assert.Contains(await Scan(_staff, Leave), new[] { BadRequest, NotFound, Conflict });
        await Database(async db =>
        {
            Assert.False(await db.Trips.AnyAsync());
            Assert.Equal(left, (await db.QueueItems.SingleAsync()).LeftAt);
        });
    }
}
