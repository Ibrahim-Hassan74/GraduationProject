using Hangfire;
using Hangfire.Common;
using Hangfire.States;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SmartMicrobus.Core;
using SmartMicrobus.Core.Domain.Entities;
using SmartMicrobus.Core.Domain.IdentityEntities;
using SmartMicrobus.Core.DTO.Common;
using SmartMicrobus.Core.DTO.Driver;
using SmartMicrobus.Core.DTO.Queue;
using SmartMicrobus.Core.DTO.Route;
using SmartMicrobus.Core.Helper;
using SmartMicrobus.Core.ServiceContracts.Common;
using SmartMicrobus.Core.ServiceContracts.Notification;
using SmartMicrobus.Core.ServiceContracts.Route;
using SmartMicrobus.Core.ServiceContracts.Staff;
using SmartMicrobus.Infrastructure;
using SmartMicrobus.Infrastructure.Data;
using System.Collections.Concurrent;
using System.Security.Claims;
using System.Security.Cryptography;
using Xunit;

namespace SmartMicrobus.SqlTests;

internal sealed class TransitScenario : IAsyncDisposable
{
    private readonly ServiceProvider _services;
    public Guid Origin { get; } = Guid.NewGuid();
    public Guid Destination { get; } = Guid.NewGuid();
    public Recorder Events { get; } = new();
    public ScenarioClock Clock { get; } = new();
    private readonly Dictionary<Guid, ClaimsPrincipal> _gateStaff = new();

    public TransitScenario(SqlServerFixture server, Action<IServiceCollection>? configure = null)
    {
        var sql = server.NewDatabase();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["QrToken:AesKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            ["Osrm:BaseUrl"] = "https://example.invalid/"
        }).Build();
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(Clock);
        services.AddSingleton<IConfiguration>(config);
        services.AddLogging();
        services.AddLocalization();
        services.AddMemoryCache();
        services.AddDbContext<ApplicationDbContext>(o => o.UseSqlServer(sql, s => s.UseNetTopologySuite()));
        services.ConfigureCore(config);
        services.ConfigureInfrastructure();
        services.AddSingleton<IQueueNotificationService>(Events);
        services.AddSingleton<IRouteTrackingNotificationService>(Events);
        services.AddSingleton<IDashboardNotificationService>(Events);
        services.AddSingleton<IBackgroundJobClient>(Events);
        configure?.Invoke(services);
        _services = services.BuildServiceProvider(validateScopes: true);
    }

    public ValueTask DisposeAsync() => _services.DisposeAsync();

    public async Task<T> Run<TService, T>(Func<TService, Task<T>> action) where TService : notnull
    {
        await using var scope = _services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<TService>());
    }

    public Task<T> Read<T>(Func<ApplicationDbContext, Task<T>> query) => Run(query);

    public async Task InitializeAsync(string? target = null)
    {
        await Read(async db =>
        {
            if (target is null) await db.Database.MigrateAsync();
            else await db.Database.MigrateAsync(target);
            db.Stations.AddRange(StationAt(Origin, "A"), StationAt(Destination, "B"));
            return await db.SaveChangesAsync();
        });
    }

    public static Station StationAt(Guid id, string name) => new()
    {
        Id = id, NameAr = name, NameEn = name, CityAr = name, CityEn = name
    };

    public Task<ApiResponse> AddRoute(Guid from, Guid to, decimal price = 12) =>
        Run<IRoutesService, ApiResponse>(routes => routes.AddRouteAsync(from,
            new RouteAddRequest { ToStationId = to, Price = price, DistanceKm = 15 }));

    public async Task<Microbus[]> PrepareAsync(int count, bool reverse = true)
    {
        await InitializeAsync();
        Assert.True((await AddRoute(Origin, Destination)).Success);
        if (reverse) Assert.True((await AddRoute(Destination, Origin, 17)).Success);
        return await Read(async db =>
        {
            var role = new ApplicationRole { Id = Guid.NewGuid(), Name = "Staff", NormalizedName = "STAFF" };
            var driverRole = new ApplicationRole { Id = Guid.NewGuid(), Name = "Driver", NormalizedName = "DRIVER" };
            db.Roles.AddRange(role, driverRole);
            var staff = new[] { Origin, Destination }.Select(stationId => new Staff
            {
                Id = Guid.NewGuid(), StationId = stationId,
                User = new ApplicationUser { Id = Guid.NewGuid(), DisplayName = "Gate", PhoneNumberConfirmed = true }
            }).ToArray();
            db.Staff.AddRange(staff);
            foreach (var member in staff)
                db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = member.User.Id, RoleId = role.Id });
            var route = await db.Routes.SingleAsync(r => r.FromStationId == Origin);
            var buses = Enumerable.Range(1, count).Select(i =>
            {
                var id = Guid.NewGuid();
                return new Microbus
                {
                    Id = Guid.NewGuid(), PlateNumber = $"B{i}", RouteId = route.Id, PassengerCount = 12,
                    Color = "Blue", Model = "Test bus", StationId = Origin,
                    DriverId = id, Driver = new Driver
                    {
                        Id = id, LicenseNumber = $"L{i}", StationId = Origin,
                        ApplicationUser = new ApplicationUser { Id = id, DisplayName = $"Driver {i}", PhoneNumberConfirmed = true }
                    }
                };
            }).ToArray();
            foreach (var bus in buses)
            {
                db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = bus.DriverId!.Value, RoleId = driverRole.Id });
                bus.QrCode = Issue(bus, bus.DriverId.Value);
            }
            db.Microbuses.AddRange(buses);
            await db.SaveChangesAsync();
            await LoadGateStaffAsync(db);
            return buses;
        });
    }

    public async Task ReloadGateStaffAsync()
    {
        await using var scope = _services.CreateAsyncScope();
        await LoadGateStaffAsync(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }

    private async Task LoadGateStaffAsync(ApplicationDbContext db)
    {
        foreach (var member in await db.Staff.AsNoTracking().Include(s => s.User).ToListAsync())
        {
            _gateStaff[member.StationId] = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, member.User.Id.ToString()),
                new Claim(ClaimTypes.Role, "Staff"),
                new Claim(CustomClaims.AuthVersion, member.User.AuthVersion.ToString()),
                new Claim(CustomClaims.StationId, member.StationId.ToString())
            }, "fixture"));
        }
    }

    // Only synthetic owners may be cleared for down-migration tests.
    public static async Task ClearFixtureOwners(ApplicationDbContext db)
    {
        await db.Microbuses.ExecuteUpdateAsync(set => set.SetProperty(b => b.StationId, (Guid?)null));
        await db.Drivers.ExecuteUpdateAsync(set => set.SetProperty(d => d.StationId, (Guid?)null));
    }

    private string Issue(Microbus bus, Guid driver)
    {
        using var scope = _services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IQrTokenService>().GenerateToken(new MicrobusQrPayload
        {
            MicrobusId = bus.Id, DriverId = driver, RouteId = bus.RouteId,
            PlateNumber = bus.PlateNumber, DriverName = "Fixture", ExpiresAt = Clock.GetUtcNow().UtcDateTime.AddYears(1)
        });
    }

    public Task<ApiResponse> Enter(Microbus bus, Guid? station = null, Guid? driver = null) =>
        Run<IStaffService, ApiResponse>(s => s.CheckInAtGateAsync(
            driver.HasValue ? Issue(bus, driver.Value) : bus.QrCode!, _gateStaff[station ?? Origin]));

    public Task<ApiResponse> Depart(Microbus bus, Guid? station = null) =>
        Run<IStaffService, ApiResponse>(s => s.CheckOutAtGateAsync(bus.QrCode!, _gateStaff[station ?? Origin]));

    public static async Task<T[]> Race<T>(params Func<Task<T>>[] actions)
    {
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = actions.Select(async action => { await start.Task; return await action(); }).ToArray();
        start.SetResult();
        return await Task.WhenAll(tasks);
    }
}

internal sealed class Recorder : IQueueNotificationService, IRouteTrackingNotificationService,
    IDashboardNotificationService, IBackgroundJobClient
{
    public ConcurrentQueue<QueueItemResponse> Added { get; } = new();
    public ConcurrentQueue<Guid> Removed { get; } = new();
    public ConcurrentQueue<Job> Scheduled { get; } = new();
    public ConcurrentQueue<Guid> ClearedEtas { get; } = new();
    public bool RejectSchedule { get; set; }
    public bool RejectAlerts { get; set; }

    public Task NotifyDriverAdded(Guid queueId, QueueItemResponse driver)
    {
        Added.Enqueue(driver);
        return Task.CompletedTask;
    }

    public Task NotifyDriverRemoved(Guid queueId, Guid driverId)
    {
        Removed.Enqueue(driverId);
        return Task.CompletedTask;
    }

    public ConcurrentQueue<(Guid Driver, Guid Trip, string Stage, DateTimeOffset ExpiresAt)> Alerts { get; } = new();
    public Task SendTripAlert(Guid driverId, Guid tripId, string stage, DateTimeOffset expiresAt)
    {
        if (RejectAlerts) throw new InvalidOperationException("Simulated SignalR outage");
        Alerts.Enqueue((driverId, tripId, stage, expiresAt));
        return Task.CompletedTask;
    }
    public Task SendDashboard(Guid driverId, DriverDashboardDTO dashboard) => Task.CompletedTask;
    public Task NotifyRouteUpdated(Guid routeId) => Task.CompletedTask;
    public ConcurrentQueue<Guid> UpdatedEtas { get; } = new();
    public Task UpdateTripEtaAsync(Guid routeId, Guid tripId, int etaMinutes)
    {
        UpdatedEtas.Enqueue(tripId);
        return Task.CompletedTask;
    }
    public void RemoveTripEta(Guid routeId, Guid tripId) => ClearedEtas.Enqueue(tripId);

    public string Create(Job job, IState state)
    {
        if (RejectSchedule) throw new InvalidOperationException("Simulated scheduler outage");
        Scheduled.Enqueue(job);
        return Guid.NewGuid().ToString("N");
    }

    public bool ChangeState(string jobId, IState state, string expectedState) => throw new NotSupportedException();
}

internal sealed class ScenarioClock : TimeProvider
{
    private DateTimeOffset _now = DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan duration) => _now += duration;
}
