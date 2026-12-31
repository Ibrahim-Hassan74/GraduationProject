using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SmartMicrobus.API.Controllers;
using SmartMicrobus.API.Hubs;
using SmartMicrobus.API.Middleware;
using SmartMicrobus.API.StartupExtensions;
using SmartMicrobus.Core;
using SmartMicrobus.Core.Domain.Entities;
using SmartMicrobus.Core.Domain.IdentityEntities;
using SmartMicrobus.Core.DTO.Common;
using SmartMicrobus.Core.Enums;
using SmartMicrobus.Core.ServiceContracts.Common;
using SmartMicrobus.Core.ServiceContracts.Route;
using SmartMicrobus.Infrastructure;
using SmartMicrobus.Infrastructure.Data;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Xunit;

namespace SmartMicrobus.SqlTests;

// Exercise the production authentication pipeline and real WebSockets on a private loopback port.
internal sealed class AuthHost : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly string _password = $"Test2!{Guid.NewGuid():N}";
    private int _phoneSuffix;
    public HttpClient Client { get; } = new();
    public ScenarioClock Clock { get; } = new();

    public AuthHost(SqlServerFixture server, IInterceptor? interceptor = null,
        ICustomWhatsAppService? messages = null, IOsrmRouteService? routing = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(AccountController).Assembly.GetName().Name
        });
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = server.NewDatabase(),
            ["Jwt:Issuer"] = "wasla-test",
            ["Jwt:Audiences:0"] = "test-client",
            ["Jwt:Key"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)),
            ["Jwt:EXPIRATION_MINUTES"] = "15",
            ["RefreshToken:EXPIRATION_MINUTES"] = "45",
            ["RefreshToken:LONG_EXPIRATION_MINUTES"] = "90",
            ["QrToken:AesKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            ["Osrm:BaseUrl"] = "https://example.invalid/",
            ["CustomWhatsApp:ApiUrl"] = "https://example.invalid/",
            ["CustomWhatsApp:Token"] = "fixture"
        });

        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        Directory.CreateDirectory("wwwroot");
        builder.Services.ConfigureWebServices(builder.Configuration);
        builder.Services.AddSingleton<Hangfire.IBackgroundJobClient>(new Recorder());
        if (interceptor != null)
            builder.Services.ConfigureDbContext<ApplicationDbContext>(options => options.AddInterceptors(interceptor));
        builder.Services.ConfigureInfrastructure();
        builder.Services.AddSingleton<TimeProvider>(Clock);
        builder.Services.ConfigureCore(builder.Configuration);
        if (messages != null)
            builder.Services.AddSingleton(messages);
        if (routing != null)
            builder.Services.AddSingleton(routing);
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        _app = builder.Build();
        _app.UseExceptionHandlingMiddleware();
        _app.UseRequestLocalization();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapControllers();
        _app.MapTransitHubs();
    }

    public async Task StartAsync()
    {
        await Run(async services =>
        {
            await services.GetRequiredService<ApplicationDbContext>().Database.MigrateAsync();
            var roles = services.GetRequiredService<RoleManager<ApplicationRole>>();
            foreach (var name in Enum.GetNames<UserRole>())
                Assert.True((await roles.CreateAsync(new ApplicationRole { Name = name })).Succeeded);
        });
        await _app.StartAsync();
        Client.BaseAddress = new Uri(_app.Urls.Single());
    }

    public async Task Run(Func<IServiceProvider, Task> action)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        await action(scope.ServiceProvider);
    }

    public async Task<ApplicationUser> CreateUser(UserRole role)
    {
        var phone = $"20100000{++_phoneSuffix:D4}";
        var user = new ApplicationUser
        {
            Id = Guid.NewGuid(), DisplayName = "Fixture", UserName = phone, PhoneNumber = phone,
            PhoneNumberConfirmed = true
        };
        await Run(async services =>
        {
            var users = services.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.True((await users.CreateAsync(user, _password)).Succeeded);
            Assert.True((await users.AddToRoleAsync(user, role.ToString())).Succeeded);
            var db = services.GetRequiredService<ApplicationDbContext>();
            if (role == UserRole.Driver)
                db.Drivers.Add(new Driver { Id = user.Id, LicenseNumber = phone });
            if (role is UserRole.Staff or UserRole.Manager)
            {
                var station = TransitScenario.StationAt(Guid.NewGuid(), phone);
                if (role == UserRole.Staff)
                    db.Staff.Add(new Staff { Id = Guid.NewGuid(), UserId = user.Id, Station = station, IsActive = true });
                else
                    db.Managers.Add(new Manager { Id = user.Id, Station = station });
            }
            await db.SaveChangesAsync();
        });
        return user;
    }

    public Task<HttpResponseMessage> TryLogin(ApplicationUser user) =>
        Client.PostAsJsonAsync("/api/v1/Account/login", new { user.PhoneNumber, Password = _password, RememberMe = true });

    public async Task<ApiSuccessResponse> Login(ApplicationUser user)
    {
        using var result = await TryLogin(user);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        return (await result.Content.ReadFromJsonAsync<ApiSuccessResponse>())!;
    }

    public Task<HttpResponseMessage> Refresh(ApiSuccessResponse tokens) =>
        Client.PostAsJsonAsync("/api/v1/Account/generate-new-jwt-token", new { tokens.Token, tokens.RefreshToken });

    public async Task<HttpStatusCode> Authorized(ApiSuccessResponse tokens, HttpMethod method, string path = "me")
    {
        using var request = new HttpRequestMessage(method, $"/api/v1/Account/{path}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.Token);
        using var result = await Client.SendAsync(request);
        return result.StatusCode;
    }

    public HubConnection Hub(string path, ApiSuccessResponse? tokens = null) =>
        new HubConnectionBuilder().WithUrl(new Uri(Client.BaseAddress!, "/hubs/" + path), options =>
        {
            options.AccessTokenProvider = () => Task.FromResult<string?>(tokens?.Token);
            options.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.WebSockets;
        }).Build();

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        if (_app.Lifetime.ApplicationStarted.IsCancellationRequested)
            await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
