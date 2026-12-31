using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using SmartMicrobus.Core.Domain.IdentityEntities;
using SmartMicrobus.Core.DTO.Common;
using SmartMicrobus.Core.DTO.Driver;
using SmartMicrobus.Core.DTO.Route;
using SmartMicrobus.Core.Enums;
using SmartMicrobus.Core.ServiceContracts.Notification;
using SmartMicrobus.Infrastructure.Data;
using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace SmartMicrobus.SqlTests;

[Collection(nameof(SqlServerFixture))]
public sealed class AuthTests(SqlServerFixture server)
{
    [Fact]
    public async Task MigrationDiscardsLegacyRefreshTokensAndPreservesAccounts()
    {
        const string wave2 = "20261230120312_TripExpiryAndReview";
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(server.NewDatabase(), o => o.UseNetTopologySuite()).Options);
        await db.Database.MigrateAsync(wave2);
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.AspNetUsers (Id, DisplayName, EmailConfirmed, PhoneNumberConfirmed, LockoutEnabled,
                TwoFactorEnabled, AccessFailedCount, IsDeleted, RefreshToken, RefreshTokenExpirationDateTime)
            VALUES ({id}, 'Legacy', 0, 1, 1, 0, 0, 0, 'discard-fixture', DATEADD(day, 1, SYSDATETIMEOFFSET()))
            """);
        await db.Database.MigrateAsync();
        var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == id);
        Assert.Null(user.RefreshTokenHash);
        Assert.Equal("Legacy", user.DisplayName);
        Assert.Equal(0, await db.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*) AS [Value] FROM sys.columns WHERE object_id = OBJECT_ID('dbo.AspNetUsers') AND name = 'RefreshToken'").SingleAsync());
        await db.Database.MigrateAsync(wave2);
        Assert.Equal(0, await db.Database.SqlQueryRaw<int>(
            "SELECT COUNT(*) AS [Value] FROM dbo.AspNetUsers WHERE RefreshToken IS NOT NULL").SingleAsync());
        await db.Database.MigrateAsync();
        Assert.Equal(id, await db.Users.Select(u => u.Id).SingleAsync());
    }

    private static async Task AssertRevoked(AuthHost host, ApiSuccessResponse tokens)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, await host.Authorized(tokens, HttpMethod.Get));
        using var refresh = await host.Refresh(tokens);
        Assert.Contains(refresh.StatusCode, new[] { HttpStatusCode.BadRequest, HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden });
    }

    [Fact]
    public async Task RefreshIsSingleUseAndBoundToTheOwner()
    {
        var barrier = new RefreshBarrier();
        await using var host = new AuthHost(server, barrier);
        await host.StartAsync();
        var driver = await host.CreateUser(UserRole.Driver);
        var current = await host.Login(driver);
        var other = await host.Login(await host.CreateUser(UserRole.Driver));
        await host.Run(async services =>
        {
            var db = services.GetRequiredService<ApplicationDbContext>();
            var stored = await db.Users.Where(u => u.Id == driver.Id).Select(u => u.RefreshTokenHash).SingleAsync();
            var digest = SHA256.HashData(Encoding.UTF8.GetBytes(current.RefreshToken));
            Assert.Equal(Convert.ToHexString(digest), stored, ignoreCase: true);
        });
        Assert.Equal(HttpStatusCode.OK, await host.Authorized(current, HttpMethod.Get));
        using var mismatched = await host.Refresh(new ApiSuccessResponse
        {
            Token = other.Token, RefreshToken = current.RefreshToken
        });
        Assert.False(mismatched.IsSuccessStatusCode);

        barrier.Enabled = true;
        var responses = await TransitScenario.Race(() => host.Refresh(current), () => host.Refresh(current));
        Assert.Equal(2, barrier.Writers);
        barrier.Enabled = false;
        using var winner = Assert.Single(responses, result => result.StatusCode == HttpStatusCode.OK);
        using var loser = Assert.Single(responses, result => result.StatusCode != HttpStatusCode.OK);
        Assert.Contains(loser.StatusCode, new[] { HttpStatusCode.BadRequest, HttpStatusCode.Unauthorized, HttpStatusCode.Conflict });
        var next = (await winner.Content.ReadFromJsonAsync<ApiSuccessResponse>())!;
        Assert.False(string.IsNullOrEmpty(next.RefreshToken));
        Assert.True(next.RefreshToken != current.RefreshToken);
        Assert.True(next.RefreshTokenExpirationDateTime > DateTimeOffset.UtcNow.AddMinutes(85));
        using var replay = await host.Refresh(current);
        Assert.False(replay.IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.OK, await host.Authorized(next, HttpMethod.Get));
        using var rotated = await host.Refresh(next);
        Assert.True(rotated.IsSuccessStatusCode);
    }

    // Force the competing requests to read the same refresh slot before either can write.
    private sealed class RefreshBarrier : DbCommandInterceptor
    {
        private readonly TaskCompletionSource _bothReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Enabled;
        public int Writers;

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Enabled && command.CommandText.Contains("UPDATE", StringComparison.OrdinalIgnoreCase) &&
                command.CommandText.Contains("RefreshTokenHash", StringComparison.Ordinal))
            {
                if (Interlocked.Increment(ref Writers) == 2)
                    _bothReady.TrySetResult();
                await _bothReady.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            }
            return result;
        }
    }

    [Fact]
    public async Task ExpiredAccessTokenCanRotateOnlyWhileRefreshSlotIsValid()
    {
        await using var host = new AuthHost(server);
        await host.StartAsync();
        var account = await host.CreateUser(UserRole.Driver);
        host.Clock.Advance(TimeSpan.FromMinutes(-20));
        var current = await host.Login(account);
        host.Clock.Advance(TimeSpan.FromMinutes(20));
        Assert.Equal(HttpStatusCode.Unauthorized, await host.Authorized(current, HttpMethod.Get));
        using var result = await host.Refresh(current);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        var next = (await result.Content.ReadFromJsonAsync<ApiSuccessResponse>())!;
        Assert.Equal(HttpStatusCode.OK, await host.Authorized(next, HttpMethod.Get));
        await host.Run(async services =>
        {
            var db = services.GetRequiredService<ApplicationDbContext>();
            await db.Users.Where(u => u.Id == account.Id).ExecuteUpdateAsync(setters =>
                setters.SetProperty(u => u.RefreshTokenExpirationDateTime, DateTimeOffset.UtcNow.AddMinutes(-1)));
        });
        using var expired = await host.Refresh(next);
        Assert.Contains(expired.StatusCode, new[] { HttpStatusCode.BadRequest, HttpStatusCode.Unauthorized });
    }

    [Fact]
    public async Task TripAlertsReachOnlyLiveDashboardSessions()
    {
        await using var host = new AuthHost(server);
        await host.StartAsync();
        var driver = await host.CreateUser(UserRole.Driver);
        var tokens = await host.Login(driver);
        await using var dashboard = host.Hub("driver-dashboard", tokens);
        var received = new TaskCompletionSource<System.Text.Json.JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        dashboard.On<System.Text.Json.JsonElement>("TripAlert", value =>
        {
            Interlocked.Increment(ref count);
            received.TrySetResult(value);
        });
        dashboard.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };
        await dashboard.StartAsync();
        await dashboard.InvokeAsync("JoinDashboard");
        var tripId = Guid.NewGuid();
        var expires = DateTimeOffset.UtcNow.AddHours(2);
        Task Push(string stage) => host.Run(services => services.GetRequiredService<IDashboardNotificationService>()
            .SendTripAlert(driver.Id, tripId, stage, expires));
        await Push("Overdue");
        var alert = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(tripId, alert.GetProperty("tripId").GetGuid());
        Assert.Equal("Overdue", alert.GetProperty("stage").GetString());
        Assert.Equal(expires, alert.GetProperty("expiresAt").GetDateTimeOffset());
        Assert.Equal(HttpStatusCode.OK, await host.Authorized(tokens, HttpMethod.Post, "logout"));
        await Push("Reminder");
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, Volatile.Read(ref count));
    }

    [Fact]
    public async Task LogoutStopsPassiveDashboardDeliveryAndNewHubCalls()
    {
        await using var host = new AuthHost(server);
        await host.StartAsync();
        var driver = await host.CreateUser(UserRole.Driver);
        var tokens = await host.Login(driver);
        await using var dashboard = host.Hub("driver-dashboard", tokens);
        await using var queue = host.Hub("driver-queue", tokens);
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var deliveries = 0;
        dashboard.On<DriverDashboardDTO>("DashboardUpdated", _ =>
        {
            Interlocked.Increment(ref deliveries);
            received.TrySetResult();
        });
        dashboard.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };
        await dashboard.StartAsync();
        await queue.StartAsync();
        await dashboard.InvokeAsync("JoinDashboard");
        await queue.InvokeAsync("JoinQueueGroup", Guid.NewGuid().ToString());
        Task Push() => host.Run(services => services.GetRequiredService<IDashboardNotificationService>()
            .SendDashboard(driver.Id, new DriverDashboardDTO { DriverId = driver.Id, Status = "Available" }));
        await Push();
        await received.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(HttpStatusCode.OK, await host.Authorized(tokens, HttpMethod.Post, "logout"));
        await Push();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, Volatile.Read(ref deliveries));
        await Assert.ThrowsAnyAsync<Exception>(() => queue.InvokeAsync("JoinQueueGroup", Guid.NewGuid().ToString()));
        await AssertRevoked(host, tokens);
        await using var live = host.Hub("route-tracking");
        await live.StartAsync();
        await live.InvokeAsync("JoinRoute", Guid.NewGuid());
    }

    [Theory]
    [InlineData("lockout")]
    [InlineData("password")]
    [InlineData("role")]
    [InlineData("delete")]
    public async Task AccountChangesRevokeSessionsPermanently(string change)
    {
        await using var host = new AuthHost(server);
        await host.StartAsync();
        var driver = await host.CreateUser(UserRole.Driver);
        var tokens = await host.Login(driver);
        if (change == "delete")
        {
            Assert.Equal(HttpStatusCode.OK, await host.Authorized(tokens, HttpMethod.Delete, "delete"));
        }
        else
        {
            await host.Run(async services =>
            {
                var users = services.GetRequiredService<UserManager<ApplicationUser>>();
                var user = (await users.FindByIdAsync(driver.Id.ToString()))!;
                switch (change)
                {
                    case "lockout":
                        Assert.True((await users.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddDays(1))).Succeeded);
                        await AssertRevoked(host, tokens);
                        Assert.True((await users.SetLockoutEndDateAsync(user, null)).Succeeded);
                        break;
                    case "role":
                        Assert.True((await users.RemoveFromRoleAsync(user, nameof(UserRole.Driver))).Succeeded);
                        await AssertRevoked(host, tokens);
                        Assert.True((await users.AddToRoleAsync(user, nameof(UserRole.Driver))).Succeeded);
                        break;
                    case "password":
                    {
                        var reset = await users.GeneratePasswordResetTokenAsync(user);
                        var password = $"New3!{Guid.NewGuid():N}";
                        using var response = await host.Client.PostAsJsonAsync("/api/v1/Account/reset-password", new
                        {
                            UserId = driver.Id, Token = reset, NewPassword = password, ConfirmPassword = password
                        });
                        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                        break;
                    }
                }
            });
        }
        await AssertRevoked(host, tokens);
    }

    [Fact]
    public async Task InactiveStaffCannotSignInAndReactivationRequiresNewSession()
    {
        await using var host = new AuthHost(server);
        await host.StartAsync();
        var user = await host.CreateUser(UserRole.Staff);
        var tokens = await host.Login(user);
        await host.Run(async services =>
        {
            var db = services.GetRequiredService<ApplicationDbContext>();
            var staff = await db.Staff.SingleAsync();
            staff.IsActive = false;
            await db.SaveChangesAsync();
            await AssertRevoked(host, tokens);
            using var result = await host.TryLogin(user);
            Assert.Contains(result.StatusCode, new[] { HttpStatusCode.Forbidden, HttpStatusCode.Unauthorized });
            staff.IsActive = true;
            await db.SaveChangesAsync();
        });
        await AssertRevoked(host, tokens);
        await host.Login(user);
    }

    [Fact]
    public async Task PassiveLocationPushSkipsLockedAccountAndStillReachesOtherSubscribers()
    {
        await using var host = new AuthHost(server);
        await host.StartAsync();
        var first = await host.CreateUser(UserRole.Passenger);
        var second = await host.CreateUser(UserRole.Passenger);
        await using var revoked = host.Hub("location-tracking", await host.Login(first));
        await using var active = host.Hub("location-tracking", await host.Login(second));
        var driver = Guid.NewGuid();
        var rejected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var received = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        revoked.On<RouteResultDTO>("ReceiveLocation", _ => { rejected.TrySetResult(); });
        revoked.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };
        active.On<RouteResultDTO>("ReceiveLocation", data => { received.TrySetResult(data.DriverId); });
        await revoked.StartAsync();
        await active.StartAsync();
        await revoked.InvokeAsync("JoinDriver", driver);
        await active.InvokeAsync("JoinDriver", driver);
        await host.Run(async services =>
        {
            var users = services.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByIdAsync(first.Id.ToString()))!;
            Assert.True((await users.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddHours(1))).Succeeded);
            await services.GetRequiredService<ILocationBroadcastService>().BroadcastDriverLocationAsync(
                driver, new RouteResultDTO { DriverId = driver }, Guid.NewGuid(), Guid.NewGuid());
        });
        Assert.Equal(driver, await received.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(rejected.Task.IsCompleted);
    }

    [Fact]
    public async Task ReopeningAStationDoesNotRestoreSessions()
    {
        await using var host = new AuthHost(server);
        await host.StartAsync();
        var user = await host.CreateUser(UserRole.Manager);
        var tokens = await host.Login(user);
        await host.Run(async services =>
        {
            var db = services.GetRequiredService<ApplicationDbContext>();
            var station = await db.Stations.SingleAsync();
            station.IsActive = false;
            await db.SaveChangesAsync();
            await AssertRevoked(host, tokens);
            station.IsActive = true;
            await db.SaveChangesAsync();
        });
        await AssertRevoked(host, tokens);
        var renewed = await host.Login(user);
        Assert.Equal(HttpStatusCode.OK, await host.Authorized(renewed, HttpMethod.Get));
    }

    [Theory]
    [InlineData(UserRole.Staff)]
    [InlineData(UserRole.Manager)]
    public async Task StationReassignmentRejectsEarlierTokensEvenAfterReturning(UserRole role)
    {
        await using var host = new AuthHost(server);
        await host.StartAsync();
        var user = await host.CreateUser(role);
        var tokens = await host.Login(user);
        Assert.Equal(HttpStatusCode.OK, await host.Authorized(tokens, HttpMethod.Get));
        await host.Run(async services =>
        {
            var db = services.GetRequiredService<ApplicationDbContext>();
            var other = TransitScenario.StationAt(Guid.NewGuid(), "B");
            db.Stations.Add(other);
            object membership = role == UserRole.Manager
                ? await db.Managers.SingleAsync()
                : await db.Staff.SingleAsync();
            var entry = db.Entry(membership).Property("StationId");
            var original = entry.CurrentValue;
            entry.CurrentValue = other.Id;
            await db.SaveChangesAsync();
            await AssertRevoked(host, tokens);
            entry.CurrentValue = original;
            await db.SaveChangesAsync();
        });
        await AssertRevoked(host, tokens);
        var renewed = await host.Login(user);
        Assert.Equal(HttpStatusCode.OK, await host.Authorized(renewed, HttpMethod.Get));
    }
}
