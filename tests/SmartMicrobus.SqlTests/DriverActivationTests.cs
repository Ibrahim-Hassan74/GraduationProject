using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmartMicrobus.Core.Domain.Entities;
using SmartMicrobus.Core.Domain.IdentityEntities;
using SmartMicrobus.Core.DTO.Common;
using SmartMicrobus.Core.Enums;
using SmartMicrobus.Core.ServiceContracts.Common;
using SmartMicrobus.Infrastructure.Data;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Xunit;
using static System.Net.HttpStatusCode;

namespace SmartMicrobus.SqlTests;

[Collection(nameof(SqlServerFixture))]
public sealed class DriverActivationTests : IAsyncLifetime
{
    private const string Phone = "201012345678";
    private const string License = "M-123";
    private readonly string _password = $"Test2!{Guid.NewGuid():N}";
    private readonly Messages _messages = new();
    private readonly AuthHost _host;
    private string _managerToken = null!;

    public DriverActivationTests(SqlServerFixture server) => _host = new AuthHost(server, messages: _messages);

    public async Task InitializeAsync()
    {
        await _host.StartAsync();
        _managerToken = (await _host.Login(await _host.CreateUser(UserRole.Manager))).Token!;
    }

    public Task DisposeAsync() => _host.DisposeAsync().AsTask();

    private sealed class Messages : ICustomWhatsAppService
    {
        public ConcurrentQueue<string> Sent { get; } = new();
        public Func<Task<bool>> Deliver { get; set; } = () => Task.FromResult(true);
        public string Code => Regex.Match(Sent.Last(), @"\*([0-9]{6})\*").Groups[1].Value;

        public Task<bool> SendMessageAsync(string phoneNumber, string message)
        {
            if (phoneNumber != Phone) throw new InvalidOperationException("Unexpected destination.");
            Sent.Enqueue(message);
            return Deliver();
        }
    }

    private Task InDatabase(Func<ApplicationDbContext, Task> action) =>
        _host.Run(s => action(s.GetRequiredService<ApplicationDbContext>()));

    private async Task<HttpResponseMessage> SendAddDriver()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/Manager/add-driver")
        {
            Content = JsonContent.Create(new { PhoneNumber = "01012345678", DriverName = "Manager record", LicenseNumber = License })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _managerToken);
        return await _host.Client.SendAsync(request);
    }

    private async Task<ApiResponseWithData<Guid>> AddDriver()
    {
        using var result = await SendAddDriver();
        var response = (await result.Content.ReadFromJsonAsync<ApiResponseWithData<Guid>>())!;
        Assert.Equal(response.Success ? OK : BadRequest, result.StatusCode);
        return response;
    }

    private async Task<Guid> Provision()
    {
        var result = await AddDriver();
        Assert.True(result.Success);
        Assert.NotEqual(Guid.Empty, result.Data);
        return result.Data;
    }

    private async Task<HttpStatusCode> Post(string path, object payload)
    {
        using var response = await _host.Client.PostAsJsonAsync("/api/v1/Account/" + path, payload);
        return response.StatusCode;
    }

    private Task<HttpStatusCode> Register(string? password = null, string license = License) =>
        Post("register-driver", new { PhoneNumber = Phone, Password = password ?? _password, LicenseNumber = license, DisplayName = "Public" });

    private Task<HttpStatusCode> Login(string? password = null) =>
        Post("login", new { PhoneNumber = Phone, Password = password ?? _password, RememberMe = true });

    private Task<HttpStatusCode> Confirm(string otp) => Post("confirm-account", new { PhoneNumber = Phone, Otp = otp });

    private Task<HttpStatusCode> Resend() => Post("resend-confirmation", new { PhoneNumber = Phone });

    private Task CheckPair(Guid id, bool activated) => InDatabase(async db =>
    {
        var user = await db.Users.SingleAsync(u => u.PhoneNumber == Phone);
        var driver = await db.Drivers.SingleAsync();
        Assert.Equal(id, user.Id);
        Assert.Equal(id, driver.Id);
        Assert.Equal(License, driver.LicenseNumber);
        Assert.Equal("Manager record", user.DisplayName);
        Assert.Equal(activated, user.PhoneNumberConfirmed);
        Assert.Equal(activated, user.PasswordHash != null);
        var roles = await (from ur in db.UserRoles join r in db.Roles on ur.RoleId equals r.Id
                           where ur.UserId == id select r.Name).ToListAsync();
        if (activated)
        {
            Assert.Equal("Driver", Assert.Single(roles));
            Assert.False(await db.DriverActivations.AnyAsync());
        }
        else Assert.Empty(roles);
    });

    [Fact]
    public async Task ConcurrentManagerCreationAndConfirmationYieldOneUsableAccount()
    {
        var created = await TransitScenario.Race(AddDriver, AddDriver);
        var id = Assert.Single(created, x => x.Success).Data;
        await CheckPair(id, false);
        Assert.Equal(BadRequest, await Register("weakpassword"));
        Assert.Equal(BadRequest, await Register(license: "different"));
        Assert.Empty(_messages.Sent);
        var responses = await TransitScenario.Race(() => Register(), () => Register());
        Assert.Contains(OK, responses);
        Assert.Contains(TooManyRequests, responses);
        Assert.Contains("تفعيل حساب السائق", Assert.Single(_messages.Sent));
        var code = _messages.Code;
        Assert.Equal(6, code.Length);
        await CheckPair(id, false);
        Assert.Equal(Unauthorized, await Login());
        Assert.Equal(Unauthorized, await Post("verify-otp", new { PhoneNumber = Phone, Otp = code }));
        var results = await TransitScenario.Race(() => Confirm(code), () => Confirm(code));
        Assert.Contains(OK, results);
        Assert.Contains(BadRequest, results);
        await CheckPair(id, true);
        Assert.Equal(BadRequest, await Confirm(code));
        Assert.Equal(BadRequest, await Register());
        Assert.Equal(BadRequest, await Post("verify-otp", new { PhoneNumber = Phone, Otp = code }));
        Assert.Equal(OK, await Login());
    }

    [Fact]
    public async Task OutstandingSendCommitsFirstAndLateSuccessCannotEnableItsReplacement()
    {
        var id = await Provision();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _messages.Deliver = () => { started.TrySetResult(); return finish.Task; };
        var first = Register();
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await InDatabase(async db =>
            {
                db.Database.SetCommandTimeout(5);
                var attempt = await db.DriverActivations.SingleAsync();
                Assert.Equal(id, attempt.UserId);
                Assert.Equal(DriverActivationDeliveryStatus.Pending, attempt.DeliveryStatus);
                Assert.Equal(_host.Clock.GetUtcNow().AddMinutes(5), attempt.ExpiresAt);
                Assert.NotEqual(_password, attempt.PendingPasswordHash);
                Assert.NotEqual(_messages.Code, attempt.OtpVerifierHash);
                Assert.NotEmpty(attempt.PendingPasswordHash);
                Assert.NotEmpty(attempt.OtpVerifierHash);
            });
            Assert.Equal(BadRequest, await Confirm(_messages.Code));
            _host.Clock.Advance(TimeSpan.FromMinutes(1));
            _messages.Deliver = () => Task.FromResult(false);
            Assert.Equal(InternalServerError, await Resend());
        }
        finally
        {
            finish.TrySetResult(true);
        }
        Assert.Equal(Conflict, await first);
        Assert.Equal(BadRequest, await Confirm(_messages.Code));
        await CheckPair(id, false);
    }

    [Fact]
    public async Task OutageAndExceptionLeaveAccountInactiveAndRetryUsesLatestPassword()
    {
        var id = await Provision();
        _messages.Deliver = () => throw new HttpRequestException("Delivery unavailable");
        Assert.Equal(InternalServerError, await Register());
        var failed = _messages.Code;
        Assert.Equal(BadRequest, await Confirm(failed));
        Assert.Equal(TooManyRequests, await Resend());
        Assert.Equal(TooManyRequests, await Register());
        Assert.Single(_messages.Sent);
        await CheckPair(id, false);
        _host.Clock.Advance(TimeSpan.FromMinutes(1));
        _messages.Deliver = () => Task.FromResult(true);
        _host.Client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
        Assert.Equal(OK, await Resend());
        Assert.Contains("activate your Wasla driver account", _messages.Sent.Last());
        var second = _messages.Code;
        Assert.NotEqual(failed, second);
        _host.Clock.Advance(TimeSpan.FromMinutes(1));
        var replacement = $"Change3!{Guid.NewGuid():N}";
        Assert.Equal(OK, await Register(replacement));
        Assert.NotEqual(second, _messages.Code);
        Assert.Equal(BadRequest, await Confirm(second));
        Assert.Equal(OK, await Confirm(_messages.Code));
        Assert.Equal(Unauthorized, await Login());
        Assert.Equal(OK, await Login(replacement));
        await CheckPair(id, true);
    }

    [Fact]
    public async Task ExpiryAndFiveConcurrentWrongGuessesRequireANewCode()
    {
        var id = await Provision();
        Assert.Equal(OK, await Register());
        var expired = _messages.Code;
        _host.Clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(BadRequest, await Confirm(expired));
        Assert.Equal(OK, await Register());
        var code = _messages.Code;
        var wrong = code == "000000" ? "111111" : "000000";
        var guesses = await TransitScenario.Race(Enumerable.Repeat<Func<Task<HttpStatusCode>>>(() => Confirm(wrong), 5).ToArray());
        Assert.All(guesses, result => Assert.Contains(result, new[] { BadRequest, TooManyRequests }));
        Assert.Contains(await Confirm(code), new[] { BadRequest, TooManyRequests });
        await CheckPair(id, false);
        _host.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(OK, await Resend());
        Assert.Equal(OK, await Confirm(_messages.Code));
        Assert.Equal(OK, await Login());
    }

    [Fact]
    public async Task PhoneOnlyResendsCannotKeepAnOldPasswordAlive()
    {
        var id = await Provision();
        Assert.Equal(OK, await Register());
        _host.Clock.Advance(TimeSpan.FromMinutes(14));
        Assert.Equal(OK, await Resend());
        _host.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(BadRequest, await Confirm(_messages.Code));
        Assert.Equal(BadRequest, await Resend());
        Assert.Equal(2, _messages.Sent.Count);
        await CheckPair(id, false);
        Assert.Equal(OK, await Register());
        Assert.Equal(OK, await Confirm(_messages.Code));
        Assert.Equal(OK, await Login());
    }

    [Fact]
    public async Task ChangingTheRegisteredLicenseRejectsTheOldAttempt()
    {
        var id = await Provision();
        Assert.Equal(OK, await Register());
        await InDatabase(db => db.Drivers.Where(d => d.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.LicenseNumber, "Updated")));
        _host.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(BadRequest, await Confirm(_messages.Code));
        Assert.Equal(BadRequest, await Resend());
        Assert.Equal(BadRequest, await Register());
        Assert.Equal(OK, await Register(license: " Updated "));
        Assert.Equal(OK, await Confirm(_messages.Code));
        Assert.Equal(OK, await Login());
    }

    [Fact]
    public async Task LegacyUnconfirmedDriverMustReplaceTheOldPasswordAndCode()
    {
        var id = await Provision();
        var stalePassword = $"Old4!{Guid.NewGuid():N}";
        string oldCode = null!;
        await _host.Run(async services =>
        {
            var users = services.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByIdAsync(id.ToString()))!;
            Assert.True((await users.AddPasswordAsync(user, stalePassword)).Succeeded);
            Assert.True((await users.AddToRoleAsync(user, "Driver")).Succeeded);
            oldCode = await services.GetRequiredService<IOtpService>().GenerateOtpAsync(user);
        });
        Assert.Equal(BadRequest, await Confirm(oldCode));
        Assert.Equal(BadRequest, await Resend());
        Assert.Empty(_messages.Sent);
        Assert.Equal(OK, await Register());
        Assert.Equal(Unauthorized, await Login(stalePassword));
        Assert.Equal(OK, await Confirm(_messages.Code));
        Assert.Equal(BadRequest, await Post("verify-otp", new { PhoneNumber = Phone, Otp = oldCode }));
        Assert.Equal(Unauthorized, await Login(stalePassword));
        Assert.Equal(OK, await Login());
        await CheckPair(id, true);
        Assert.Equal(OK, await Post("forgot-password", new { PhoneNumber = Phone }));
        Assert.Equal(OK, await Post("verify-otp", new { PhoneNumber = Phone, Otp = _messages.Code }));
    }

    [Fact]
    public async Task ChangedAccountStateInvalidatesTheOutstandingAttempt()
    {
        var id = await Provision();
        Assert.Equal(OK, await Register());
        var code = _messages.Code;
        await InDatabase(async db =>
        {
            var user = await db.Users.SingleAsync(u => u.Id == id);
            user.LockoutEnd = _host.Clock.GetUtcNow().AddHours(1);
            await db.SaveChangesAsync();
        });
        Assert.Equal(BadRequest, await Confirm(code));
        await InDatabase(async db =>
        {
            var user = await db.Users.SingleAsync(u => u.Id == id);
            user.LockoutEnd = null;
            await db.SaveChangesAsync();
        });
        Assert.Equal(BadRequest, await Confirm(code));
        await CheckPair(id, false);
        _host.Clock.Advance(TimeSpan.FromMinutes(1));
        await _host.Run(async services =>
        {
            var users = services.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByIdAsync(id.ToString()))!;
            Assert.True((await users.AddToRoleAsync(user, "Manager")).Succeeded);
        });
        Assert.Equal(BadRequest, await Register());
        Assert.Equal(BadRequest, await Resend());
        Assert.Single(_messages.Sent);
    }

    [Fact]
    public async Task MissingDriverOrAmbiguousPhoneCannotBeClaimed()
    {
        Assert.Equal(BadRequest, await Register());
        var id = await Provision();
        await InDatabase(async db =>
        {
            db.Users.Add(new ApplicationUser { Id = Guid.NewGuid(), UserName = "conflict", PhoneNumber = Phone });
            await db.SaveChangesAsync();
        });
        Assert.Equal(BadRequest, await Register());
        Assert.Equal(BadRequest, await Confirm("123456"));
        Assert.Equal(BadRequest, await Resend());
        await InDatabase(async db =>
        {
            await db.Users.Where(u => u.UserName == "conflict").ExecuteDeleteAsync();
            await db.Drivers.Where(d => d.Id == id).ExecuteDeleteAsync();
        });
        Assert.Equal(BadRequest, await Register());
        Assert.Equal(BadRequest, await Resend());
        Assert.Empty(_messages.Sent);
    }

    [Fact]
    public async Task FailedDriverWriteLeavesNoOrphanIdentity()
    {
        await InDatabase(db => db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE dbo.Drivers ADD CONSTRAINT TestRejectDriver CHECK (1 = 0)"));
        using var response = await SendAddDriver();
        Assert.Equal(InternalServerError, response.StatusCode);
        await InDatabase(async db =>
        {
            Assert.False(await db.Users.AnyAsync(u => u.PhoneNumber == Phone));
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE dbo.Drivers DROP CONSTRAINT TestRejectDriver");
        });
        await CheckPair(await Provision(), false);
    }

    [Fact]
    public async Task FailedRoleWriteRollsBackActivationAndCodeConsumption()
    {
        var id = await Provision();
        Assert.Equal(OK, await Register());
        await InDatabase(db => db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE dbo.AspNetUserRoles WITH NOCHECK ADD CONSTRAINT TestRejectRole CHECK (1 = 0)"));
        Assert.Equal(InternalServerError, await Confirm(_messages.Code));
        await CheckPair(id, false);
        await InDatabase(db => db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE dbo.AspNetUserRoles DROP CONSTRAINT TestRejectRole"));
        Assert.Equal(OK, await Confirm(_messages.Code));
        await CheckPair(id, true);
    }

    [Fact]
    public async Task MigrationRoundTripPreservesDriverAndDiscardsPendingCredentials()
    {
        var id = await Provision();
        Assert.Equal(OK, await Register());
        var discarded = _messages.Code;
        await InDatabase(async db =>
        {
            // Recreate an unmapped pre-T7 driver before rolling back through the ownership migration.
            await db.Drivers.Where(d => d.Id == id).ExecuteUpdateAsync(s => s.SetProperty(d => d.StationId, (Guid?)null));
            await db.Database.MigrateAsync("20261230121640_RevocableSessions");
            Assert.Equal(0, await db.Database.SqlQueryRaw<int>(
                "SELECT COUNT(*) AS [Value] FROM sys.tables WHERE name = 'DriverActivations'").SingleAsync());
            await db.Database.MigrateAsync();
            Assert.False(await db.DriverActivations.AnyAsync());
        });
        await CheckPair(id, false);
        Assert.Equal(BadRequest, await Confirm(discarded));
        Assert.Equal(OK, await Register());
        Assert.Equal(OK, await Confirm(_messages.Code));
    }

    [Fact]
    public async Task PassengerRegistrationStillUsesItsOwnConfirmation()
    {
        Assert.Equal(OK, await Post("register-passanger", new { Name = "Passenger", PhoneNumber = Phone, Password = _password }));
        Assert.Equal(BadRequest, await Register());
        Assert.Equal(TooManyRequests, await Resend());
        _host.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(OK, await Resend());
        Assert.Equal(OK, await Confirm(_messages.Code));
        Assert.Equal(OK, await Login());
        await InDatabase(async db =>
        {
            Assert.Empty(await db.Drivers.ToListAsync());
            Assert.Empty(await db.DriverActivations.ToListAsync());
        });
    }
}
