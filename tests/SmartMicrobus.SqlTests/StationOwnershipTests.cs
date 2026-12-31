using ClosedXML.Excel;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmartMicrobus.Core.Domain.Entities;
using SmartMicrobus.Core.DTO.Common;
using SmartMicrobus.Core.DTO.Driver;
using SmartMicrobus.Core.DTO.Route;
using SmartMicrobus.Core.Enums;
using SmartMicrobus.Core.Helper;
using SmartMicrobus.Core.ServiceContracts.Common;
using SmartMicrobus.Core.ServiceContracts.Driver;
using SmartMicrobus.Core.ServiceContracts.Notification;
using SmartMicrobus.Core.ServiceContracts.Route;
using SmartMicrobus.Infrastructure.Data;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using Xunit;
using static System.Net.Http.HttpMethod;
using static System.Net.HttpStatusCode;

namespace SmartMicrobus.SqlTests;

[Collection(nameof(SqlServerFixture))]
public sealed class StationOwnershipTests(SqlServerFixture server) : IAsyncLifetime
{
    private readonly AuthHost _host = new(server, routing: new Routing());
    private sealed class Routing : IOsrmRouteService
    {
        public Task<RouteResult> GetRouteAsync(RouteRequest request) =>
            Task.FromResult(new RouteResult { Duration = 10, Coordinates = [] });
    }
    private ApiSuccessResponse _a = null!, _b = null!;
    private Guid _origin, _destination, _outbound, _return;
    private const string Plate = "BUS123";
    private const string License = "A-LICENCE";

    public async Task InitializeAsync()
    {
        await _host.StartAsync();
        var first = await _host.CreateUser(UserRole.Manager);
        var second = await _host.CreateUser(UserRole.Manager);
        _a = await _host.Login(first);
        _b = await _host.Login(second);
        await InDatabase(async db =>
        {
            _origin = (await db.Managers.SingleAsync(m => m.Id == first.Id)).StationId;
            _destination = (await db.Managers.SingleAsync(m => m.Id == second.Id)).StationId;
        });
        await Success(_a, Post, "Routes/add-route", new { ToStationId = _destination, Price = 14, DistanceKm = 10 });
        await Success(_b, Post, "Routes/add-route", new { ToStationId = _origin, Price = 19, DistanceKm = 10 });
        await InDatabase(async db =>
        {
            _outbound = (await db.Routes.SingleAsync(r => r.FromStationId == _origin)).Id;
            _return = (await db.Routes.SingleAsync(r => r.FromStationId == _destination)).Id;
        });
    }

    public Task DisposeAsync() => _host.DisposeAsync().AsTask();

    private Task InDatabase(Func<ApplicationDbContext, Task> action) =>
        _host.Run(services => action(services.GetRequiredService<ApplicationDbContext>()));

    private async Task<HttpResponseMessage> Request(ApiSuccessResponse? caller, HttpMethod method, string path, object? payload = null)
    {
        using var request = new HttpRequestMessage(method, "/api/v1/" + path);
        if (caller != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", caller.Token);
        if (payload != null) request.Content = JsonContent.Create(payload);
        return await _host.Client.SendAsync(request);
    }

    private async Task<string> Success(ApiSuccessResponse caller, HttpMethod method, string path, object? payload = null)
    {
        using var response = await Request(caller, method, path, payload);
        Assert.True(response.IsSuccessStatusCode, $"{method} {path} returned {response.StatusCode}");
        return await response.Content.ReadAsStringAsync();
    }

    private async Task Denied(ApiSuccessResponse caller, HttpMethod method, string path, object? payload = null)
    {
        using var response = await Request(caller, method, path, payload);
        Assert.True(response.StatusCode is Forbidden or NotFound, $"{method} {path} returned {response.StatusCode}");
    }

    private async Task<string[]> Export(ApiSuccessResponse caller, string name)
    {
        using var response = await Request(caller, Get, $"Manager/export-{name}");
        Assert.Equal(OK, response.StatusCode);
        using var workbook = new XLWorkbook(await response.Content.ReadAsStreamAsync());
        return workbook.Worksheet(1).CellsUsed().Select(c => c.GetString()).ToArray();
    }

    private async Task<Guid> AddDriver(ApiSuccessResponse manager, string license = License, string phone = "01011111111")
    {
        await Success(manager, Post, "Manager/add-driver", new
        {
            PhoneNumber = phone, DriverName = "Local driver", LicenseNumber = license, StationId = _destination
        });
        var id = Guid.Empty;
        await InDatabase(async db => id = (await db.Drivers.SingleAsync(d => d.LicenseNumber == license)).Id);
        return id;
    }

    private static object Bus(Guid routeId, string plate, Guid fakeOwner) => new
    {
        RouteId = routeId, PlateNumber = plate, StationId = fakeOwner, PassengerCount = 12, Model = "Local bus", Color = "red"
    };

    private async Task<Guid> AddBus(ApiSuccessResponse manager, Guid routeId, string plate = Plate)
    {
        await Success(manager, Post, "Manager/add-microbus", Bus(routeId, plate, _destination));
        var id = Guid.Empty;
        await InDatabase(async db => id = (await db.Microbuses.SingleAsync(m => m.PlateNumber == plate)).Id);
        return id;
    }

    private async Task<(Guid DriverId, Guid BusId)> AssignedPair()
    {
        var driverId = await AddDriver(_a);
        var busId = await AddBus(_a, _outbound);
        await Success(_a, Post, "Manager/assign-driver-microbus", new { driverId, MicrobusId = busId });
        return (driverId, busId);
    }

    private async Task<(ApiSuccessResponse Token, int Reason)> Passenger()
    {
        var passenger = await _host.CreateUser(UserRole.Passenger);
        var reason = new ReportReason { NameAr = "سبب", NameEn = "Reason" };
        await InDatabase(async db =>
        {
            db.Passangers.Add(new Passenger { Id = passenger.Id });
            db.ReportReasons.Add(reason);
            await db.SaveChangesAsync();
        });
        return (await _host.Login(passenger), reason.Id);
    }

    [Fact]
    public async Task LiveScopeAcceptsEitherClaimAndRejectsAmbiguityOrStaleAssignment()
    {
        var staff = await _host.Login(await _host.CreateUser(UserRole.Staff));
        var driver = await _host.Login(await _host.CreateUser(UserRole.Driver));
        await _host.Run(async services =>
        {
            var jwt = services.GetRequiredService<IJwtService>();
            var validator = services.GetRequiredService<IAuthSessionValidator>();
            var manager = jwt.GetPrincipalFromJwtToken(_a.Token)!;
            Assert.Equal(_origin.ToString(), manager.FindFirstValue("station_id"));
            Assert.Equal(_origin.ToString(), manager.FindFirstValue("StationId"));
            Assert.True(await validator.IsValidAsync(manager));
            Assert.True(await validator.IsValidAsync(jwt.GetPrincipalFromJwtToken(staff.Token)!));

            ClaimsPrincipal Scope(params Claim[] claims)
            {
                var identity = new ClaimsIdentity(manager.Claims.Where(c => c.Type is not ("station_id" or "StationId")), "fixture");
                identity.AddClaims(claims);
                return new ClaimsPrincipal(identity);
            }

            var canonical = new Claim("station_id", _origin.ToString());
            var legacy = new Claim("StationId", _origin.ToString());
            Assert.True(await validator.IsValidAsync(Scope(canonical)));
            Assert.True(await validator.IsValidAsync(Scope(legacy)));
            foreach (var invalid in new[]
            {
                Scope(), Scope(new Claim("StationId", "bad")), Scope(new Claim("station_id", Guid.Empty.ToString())),
                Scope(canonical, canonical), Scope(legacy, legacy), Scope(canonical, new Claim("StationId", "bad")),
                Scope(legacy, new Claim("station_id", _destination.ToString()))
            })
            {
                Assert.False(invalid.TryGetStationId(out _));
                Assert.False(await validator.IsValidAsync(invalid));
            }
            Assert.False(await validator.IsValidAsync(Scope(new Claim("station_id", _destination.ToString()))));
            var unscoped = jwt.GetPrincipalFromJwtToken(driver.Token)!;
            ((ClaimsIdentity)unscoped.Identity!).AddClaim(canonical);
            Assert.False(await validator.IsValidAsync(unscoped));
        });

        // Simulate a legacy reassignment that missed the normal AuthVersion rotation.
        await InDatabase(db => db.Managers.Where(m => m.StationId == _origin)
            .ExecuteUpdateAsync(set => set.SetProperty(m => m.StationId, _destination)));
        using var stale = await Request(_a, Get, "Routes/all");
        Assert.Equal(Unauthorized, stale.StatusCode);
        using var refresh = await _host.Refresh(_a);
        Assert.False(refresh.IsSuccessStatusCode);
    }

    [Fact]
    public async Task RoutesAreSharedButOnlyTheOriginCanChangeThem()
    {
        var other = await _host.Login(await _host.CreateUser(UserRole.Manager));
        var changes = new { RouteId = _outbound, ToAr = "محطة", ToEn = "End", Price = 15, DistanceKm = 11 };
        foreach (var manager in new[] { _a, _b })
        {
            Assert.Contains(_outbound.ToString(), await Success(manager, Get, "Routes/all"));
            await Success(manager, Get, $"Routes/{_outbound}");
        }
        await Denied(other, Get, $"Routes/{_outbound}");
        Assert.DoesNotContain(_outbound.ToString(), await Success(other, Get, "Routes/all"));
        await Denied(_b, Patch, "Routes/update-route", changes);
        await Denied(_b, Delete, $"Routes/delete-route?routeId={_outbound}");
        await InDatabase(async db => Assert.Equal(14m, (await db.Routes.SingleAsync(r => r.Id == _outbound)).Price));
        await Success(_a, Patch, "Routes/update-route", changes);
        await InDatabase(async db =>
        {
            Assert.Equal(15m, (await db.Routes.SingleAsync(r => r.Id == _outbound)).Price);
            Assert.Equal(19m, (await db.Routes.SingleAsync(r => r.Id == _return)).Price);
        });
        await Success(_a, Delete, $"Routes/delete-route?routeId={_outbound}");
        await InDatabase(async db => Assert.False(await db.Queues.AnyAsync(q => q.RouteId == _outbound)));
    }

    [Fact]
    public async Task CreationAndAssignmentRequireLocalResourcesEvenOnASharedRoute()
    {
        var driver = await AddDriver(_a);
        var foreign = await AddDriver(_b, "B-LICENCE", "01022222222");
        var bus = await AddBus(_a, _outbound);
        var otherBus = await AddBus(_b, _return, "BUS456");
        const string assign = "Manager/assign-driver-microbus";
        await Denied(_b, Post, "Manager/add-microbus", Bus(_outbound, "FORGED", _origin));
        await Denied(_b, Put, $"Manager/update-microbus/{bus}", new { Color = "changed" });
        await Denied(_b, Delete, $"Manager/delete-microbus/{bus}");
        await Denied(_a, Put, $"Manager/update-microbus/{bus}", new { RouteId = _return });
        await Denied(_b, Post, assign, new { DriverId = driver, MicrobusId = bus });
        await Denied(_a, Post, assign, new { DriverId = foreign, MicrobusId = bus });
        await Denied(_a, Post, assign, new { DriverId = driver, MicrobusId = otherBus });
        await InDatabase(async db =>
        {
            Assert.Equal(_origin, (await db.Drivers.SingleAsync(d => d.Id == driver)).StationId);
            Assert.Equal(2, await db.Microbuses.CountAsync());
            var unchanged = await db.Microbuses.SingleAsync(m => m.Id == bus);
            Assert.Equal(_origin, unchanged.StationId);
            Assert.Equal(_outbound, unchanged.RouteId);
            Assert.Equal("red", unchanged.Color);
            Assert.True(unchanged.IsActive);
            Assert.Null(unchanged.DriverId);
            Assert.Null(unchanged.QrCode);
        });

        Assert.Contains(License, await Success(_a, Get, "Manager/station-drivers"));
        Assert.DoesNotContain(License, await Success(_b, Get, "Manager/station-drivers"));
        await Success(_a, Put, $"Manager/update-microbus/{bus}", new { Color = "blue", StationId = _destination });
        await Success(_a, Post, assign, new { DriverId = driver, MicrobusId = bus });
        await Success(_b, Delete, $"Manager/delete-microbus/{otherBus}");
        await InDatabase(async db =>
        {
            var updated = await db.Microbuses.SingleAsync(m => m.Id == bus);
            Assert.Equal("blue", updated.Color);
            Assert.Equal(_origin, updated.StationId);
            Assert.Equal(driver, updated.DriverId);
            Assert.NotNull(updated.QrCode);
            Assert.False((await db.Microbuses.SingleAsync(m => m.Id == otherBus)).IsActive);
        });
    }

    [Fact]
    public async Task PrivateDetailsListsAndSpreadsheetsAreOwnerOnly()
    {
        var (driver, bus) = await AssignedPair();
        var platePath = $"Driver/get-by-plate-number?plateNumber={Plate}";
        foreach (var path in new[] { $"Driver/{driver}", $"Driver/license/{License}", platePath, $"Microbus/{bus}" })
        {
            await Success(_a, Get, path);
            await Denied(_b, Get, path);
        }
        using var anonymous = await Request(null, Get, platePath);
        Assert.Equal(Unauthorized, anonymous.StatusCode);
        var staff = await _host.Login(await _host.CreateUser(UserRole.Staff));
        await Denied(staff, Get, platePath);
        Assert.Contains(bus.ToString(), await Success(_a, Get, "Microbus"));
        Assert.DoesNotContain(bus.ToString(), await Success(_b, Get, "Microbus"));
        Assert.Contains(driver.ToString(), await Success(_a, Get, "Manager/station-drivers"));
        Assert.DoesNotContain(driver.ToString(), await Success(_b, Get, "Manager/station-drivers"));
        Assert.Contains(driver.ToString(), await Export(_a, "station-drivers"));
        Assert.DoesNotContain(driver.ToString(), await Export(_b, "station-drivers"));
        Assert.Contains(bus.ToString(), await Export(_a, "station-microbuses"));
        Assert.DoesNotContain(bus.ToString(), await Export(_b, "station-microbuses"));

        // A partial transfer must not carry the other station's private data across a navigation.
        await InDatabase(db => db.Drivers.Where(d => d.Id == driver)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.StationId, _destination)));
        await Denied(_a, Get, $"Driver/{driver}");
        Assert.DoesNotContain(Plate, await Success(_b, Get, "Manager/station-drivers"));
        Assert.DoesNotContain("Local driver", await Success(_a, Get, "Microbus"));
        using var detail = System.Text.Json.JsonDocument.Parse(await Success(_a, Get, $"Microbus/{bus}"));
        foreach (var field in new[] { "driverId", "driverName", "qrCode" })
            Assert.False(detail.RootElement.TryGetProperty(field, out var value) && value.ValueKind != System.Text.Json.JsonValueKind.Null);
        Assert.DoesNotContain(Plate, await Export(_b, "station-drivers"));
        await Denied(_b, Get, platePath);
    }

    [Fact]
    public async Task ReportRetainsItsOriginalStationAfterTransfer()
    {
        var (driver, bus) = await AssignedPair();
        var (token, reason) = await Passenger();
        const string details = "Complaint from origin";
        await Success(token, Post, "Report", new
        {
            PlateNumber = Plate, ReasonIds = new[] { reason }, Description = details, StationId = _destination
        });
        var reportId = Guid.Empty;
        await InDatabase(async db =>
        {
            var report = await db.DriverReports.SingleAsync();
            reportId = report.Id;
            Assert.Equal(_origin, report.StationId);
            Assert.Equal(driver, report.DriverId);
        });
        var path = $"Report/admin/{reportId}";
        var update = new { Status = "Reviewed" };
        await Denied(_b, Get, path);
        await Denied(_b, Patch, path + "/status", update);
        await InDatabase(async db =>
        {
            Assert.Equal(ReportStatus.Pending, (await db.DriverReports.SingleAsync()).Status);
            (await db.Drivers.SingleAsync(d => d.Id == driver)).StationId = _destination;
            (await db.Users.SingleAsync(u => u.Id == driver)).DisplayName = "New private name";
            var transferred = await db.Microbuses.SingleAsync(m => m.Id == bus);
            transferred.StationId = _destination;
            transferred.RouteId = _return;
            await db.SaveChangesAsync();
        });
        await Success(_b, Get, $"Driver/{driver}");
        await Denied(_a, Get, $"Driver/{driver}");
        Assert.Contains(details, await Success(token, Get, $"Report/{reportId}"));
        var retained = await Success(_a, Get, path);
        Assert.Contains(details, retained);
        Assert.DoesNotContain("New private name", retained);
        Assert.Contains(reportId.ToString(), await Success(_a, Get, "Report/admin/all"));
        Assert.DoesNotContain(reportId.ToString(), await Success(_b, Get, "Report/admin/all"));
        var exported = await Export(_a, "reports");
        Assert.Contains(details, exported);
        Assert.DoesNotContain("New private name", exported);
        Assert.DoesNotContain(details, await Export(_b, "reports"));
        await Denied(_b, Get, path);
        await Denied(_b, Patch, path + "/status", update);
        var revisedReason = new ReportReason { NameAr = "تعديل", NameEn = "Revised" };
        await InDatabase(async db =>
        {
            db.ReportReasons.Add(revisedReason);
            await db.SaveChangesAsync();
        });
        await Success(token, Put, $"Report/{reportId}", new
        {
            PlateNumber = Plate, ReasonIds = new[] { revisedReason.Id }, Description = "Edited after transfer"
        });
        Assert.Contains("Edited after transfer", await Success(_a, Get, path));
        await Denied(_b, Get, path);
        await Success(_a, Patch, path + "/status", update);
        await InDatabase(async db =>
        {
            var report = await db.DriverReports.Include(r => r.Reasons).SingleAsync();
            Assert.Equal(revisedReason.Id, Assert.Single(report.Reasons).ReportReasonId);
            Assert.Equal(driver, report.DriverId);
            Assert.Equal(_origin, report.StationId);
            Assert.Equal(ReportStatus.Reviewed, report.Status);
        });
    }

    [Fact]
    public async Task PassengerCannotMoveAReportToAnotherStationsDriver()
    {
        var (driver, _) = await AssignedPair();
        var otherDriver = await AddDriver(_b, "B-LICENCE", "01022222222");
        var otherBus = await AddBus(_b, _return, "BUS456");
        await Success(_b, Post, "Manager/assign-driver-microbus", new { DriverId = otherDriver, MicrobusId = otherBus });
        var (token, reason) = await Passenger();
        object Report(string plate) => new { PlateNumber = plate, ReasonIds = new[] { reason }, Description = "details" };
        await Success(token, Post, "Report", Report(Plate));
        var id = Guid.Empty;
        await InDatabase(async db => id = (await db.DriverReports.SingleAsync()).Id);
        using var denied = await Request(token, Put, $"Report/{id}", Report("BUS456"));
        Assert.Contains(denied.StatusCode, new[] { BadRequest, Forbidden, NotFound, Conflict });
        await Success(token, Put, $"Report/{id}", Report(Plate));
        await InDatabase(async db =>
        {
            var report = await db.DriverReports.SingleAsync();
            Assert.Equal(_origin, report.StationId);
            Assert.Equal(driver, report.DriverId);
            Assert.Equal(Plate, report.PlateNumber);
        });
    }

    [Fact]
    public async Task ManagerHistoryAndTotalsAreLimitedToDeparturesAndCurrentDriverOwnership()
    {
        var (driver, bus) = await AssignedPair();
        var started = new DateTimeOffset(2026, 1, 15, 10, 0, 0, TimeSpan.Zero);
        Trip TripAt(Guid station, Guid route, decimal amount) => new()
        {
            Id = Guid.NewGuid(), DriverId = driver, MicrobusId = bus,
            RouteId = route, StationId = station, TotalAmount = amount,
            StartedAt = started, EndedAt = started.AddMinutes(30), Status = TripStatus.Completed
        };
        var first = TripAt(_origin, _outbound, 123);
        var second = TripAt(_destination, _return, 987);
        await InDatabase(async db =>
        {
            db.Trips.AddRange(first, second);
            await db.SaveChangesAsync();
        });

        const string dates = "fromDate=2026-01-01&toDate=2026-02-01";
        var path = $"Manager/{driver}/driver-history?{dates}";
        var data = await Success(_a, Get, path);
        using var json = System.Text.Json.JsonDocument.Parse(data);
        Assert.Equal(1, json.RootElement.GetProperty("totalCount").GetInt32());
        Assert.Equal(123m, json.RootElement.GetProperty("data").GetProperty("totalAmount").GetDecimal());
        await Denied(_b, Get, path);
        const string export = "station-data?startDate=2026-01-01&endDate=2026-02-01";
        var originRows = await Export(_a, export);
        var destinationRows = await Export(_b, export);
        Assert.Contains(first.Id.ToString(), originRows);
        Assert.DoesNotContain(second.Id.ToString(), originRows);
        Assert.Contains(second.Id.ToString(), destinationRows);
        Assert.DoesNotContain(first.Id.ToString(), destinationRows);
        Assert.DoesNotContain("Local driver", destinationRows);

        await InDatabase(db => db.Drivers.Where(d => d.Id == driver)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.StationId, _destination)));
        await Denied(_a, Get, path);
        using var after = System.Text.Json.JsonDocument.Parse(await Success(_b, Get, path));
        Assert.Equal(987m, after.RootElement.GetProperty("data").GetProperty("totalAmount").GetDecimal());
        await _host.Run(async services =>
        {
            var history = await services.GetRequiredService<ITripService>().GetDriverHistoryAsync(driver,
                new DriverHistoryRequest { FromDate = new DateTime(2026, 1, 1), ToDate = new DateTime(2026, 2, 1) });
            var own = Assert.IsType<ApiResponseWithData<DriverHistoryResponse>>(history).Data!;
            Assert.Equal(2, own.TotalCount);
            Assert.Equal(1110m, own.TotalAmount);
        });
    }

    [Fact]
    public async Task MigrationNeverGuessesOwnersFromARouteOrCurrentAssignment()
    {
        var (driver, bus) = await AssignedPair();
        var (passenger, reason) = await Passenger();
        var report = Guid.NewGuid();
        await InDatabase(async db =>
        {
            const string previous = "20261230133747_DriverActivationAttempts";
            var owner = await db.Passangers.Select(p => p.Id).SingleAsync();
            db.DriverReports.Add(new DriverReport
            {
                Id = report, PassengerId = owner, PlateNumber = Plate, DriverId = driver, StationId = _origin
            });
            await db.SaveChangesAsync();
            var blocked = await Assert.ThrowsAsync<SqlException>(() => db.Database.MigrateAsync(previous));
            Assert.Equal(51011, blocked.Number);
            await db.DriverReports.ExecuteUpdateAsync(s => s.SetProperty(r => r.StationId, (Guid?)null));
            await db.Drivers.ExecuteUpdateAsync(s => s.SetProperty(d => d.StationId, (Guid?)null));
            await db.Microbuses.ExecuteUpdateAsync(s => s.SetProperty(m => m.StationId, (Guid?)null));
            await db.Database.MigrateAsync(previous);
            await db.Database.MigrateAsync();
            db.ChangeTracker.Clear();
            Assert.Null((await db.Drivers.SingleAsync()).StationId);
            Assert.Null((await db.Microbuses.SingleAsync()).StationId);
            Assert.Null((await db.DriverReports.SingleAsync()).StationId);
        });
        foreach (var manager in new[] { _a, _b })
        {
            await Denied(manager, Get, $"Driver/{driver}");
            await Denied(manager, Get, $"Microbus/{bus}");
            await Denied(manager, Delete, $"Manager/delete-microbus/{bus}");
            await Denied(manager, Get, $"Report/admin/{report}");
            await Denied(manager, Patch, $"Report/admin/{report}/status", new { Status = "Reviewed" });
            Assert.DoesNotContain(Plate, await Export(manager, "reports"));
        }
        await Success(passenger, Get, $"Report/{report}");
        var (another, _) = await Passenger();
        using var unknown = await Request(another, Post, "Report", new { PlateNumber = Plate, ReasonIds = new[] { reason } });
        Assert.Contains(unknown.StatusCode, new[] { BadRequest, NotFound, Conflict });
        await InDatabase(async db =>
        {
            Assert.Single(await db.DriverReports.ToListAsync());
            Assert.True((await db.Microbuses.SingleAsync()).IsActive);
        });
    }

    [Fact]
    public async Task TrackingChecksBothTheActiveRouteAndEachLaterSignalRUpdate()
    {
        var (driver, bus) = await AssignedPair();
        var third = await _host.Login(await _host.CreateUser(UserRole.Manager));
        await InDatabase(async db =>
        {
            db.Trips.Add(new Trip
            {
                Id = Guid.NewGuid(), DriverId = driver, MicrobusId = bus, StationId = _origin,
                RouteId = _outbound, StartedAt = DateTimeOffset.UtcNow, Status = TripStatus.Started
            });
            await db.SaveChangesAsync();
        });
        await using var destination = _host.Hub("location-tracking", _b);
        await using var unrelated = _host.Hub("location-tracking", third);
        var received = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
        destination.On<RouteResultDTO>("ReceiveLocation", location => { received.TrySetResult(location.Duration); });
        await destination.StartAsync();
        await unrelated.StartAsync();
        await destination.InvokeAsync("JoinDriver", driver);
        await Assert.ThrowsAsync<Microsoft.AspNetCore.SignalR.HubException>(() => unrelated.InvokeAsync("JoinDriver", driver));
        await _host.Run(async services =>
        {
            var notifications = services.GetRequiredService<ILocationBroadcastService>();
            // A later assignment outside the subscribed manager's station must not leak its location.
            await notifications.BroadcastDriverLocationAsync(driver, new RouteResultDTO { DriverId = driver, Duration = 90 },
                _origin, Guid.NewGuid());
            await notifications.BroadcastDriverLocationAsync(driver, new RouteResultDTO { DriverId = driver, Duration = 10 },
                _origin, _destination);
        });
        Assert.Equal(10, await received.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        var path = $"Driver/location/{driver}";
        await Success(_a, Get, path);
        await Success(_b, Get, path);
        await Denied(third, Get, path);
    }

    [Fact]
    public async Task StaleVehicleUpdatesCannotOverwriteAnOwnershipChange()
    {
        var id = await AddBus(_a, _outbound);
        await InDatabase(async original =>
        {
            var bus = await original.Microbuses.SingleAsync(m => m.Id == id);
            await InDatabase(db => db.Microbuses.Where(m => m.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.StationId, _destination)));
            bus.Color = "stale";
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => original.SaveChangesAsync());
        });
        await InDatabase(async db =>
        {
            var bus = await db.Microbuses.SingleAsync(m => m.Id == id);
            Assert.Equal("red", bus.Color);
            Assert.Equal(_destination, bus.StationId);
        });
    }

    [Fact]
    public async Task LicenseLookupScopesBeforeSelectingAMatchingDriver()
    {
        var first = await AddDriver(_a);
        var second = await AddDriver(_b, "B-LICENCE", "01022222222");
        await InDatabase(db => db.Drivers.Where(d => d.Id == second)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.LicenseNumber, License)));
        var path = $"Driver/license/{License}";
        Assert.Contains(first.ToString(), await Success(_a, Get, path));
        Assert.Contains(second.ToString(), await Success(_b, Get, path));
    }

    [Fact]
    public async Task ReportCreationRejectsMixedOwnersAndAmbiguousNormalizedPlates()
    {
        var (driver, _) = await AssignedPair();
        var (passenger, reason) = await Passenger();
        var request = new { PlateNumber = Plate, ReasonIds = new[] { reason }, Description = "Test report" };
        await InDatabase(db => db.Drivers.Where(d => d.Id == driver)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.StationId, _destination)));
        using var mixed = await Request(passenger, Post, "Report", request);
        Assert.Equal(BadRequest, mixed.StatusCode);

        await InDatabase(async db =>
        {
            (await db.Drivers.SingleAsync(d => d.Id == driver)).StationId = _origin;
            db.Microbuses.Add(new Microbus
            {
                Id = Guid.NewGuid(), RouteId = _return, StationId = _destination,
                PlateNumber = " " + Plate, Model = "Legacy", Color = "Blue", PassengerCount = 12
            });
            await db.SaveChangesAsync();
        });
        using var ambiguous = await Request(passenger, Post, "Report", request);
        Assert.Equal(BadRequest, ambiguous.StatusCode);
        await InDatabase(async db => Assert.False(await db.DriverReports.AnyAsync()));
    }
}
