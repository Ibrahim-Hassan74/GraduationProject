using Hangfire;
using SmartMicrobus.Core.BackgroundJobs.Interfaces;
using Microsoft.Extensions.Options;
using SmartMicrobus.API.Filters;
using SmartMicrobus.API.Hubs;
using SmartMicrobus.API.Middleware;
using SmartMicrobus.API.StartupExtensions;
using SmartMicrobus.Core;
using SmartMicrobus.Infrastructure;

if (DatabaseProvisioner.HasProvisionFlag(args))
{
    if (args.Length != 1)
    {
        Console.Error.WriteLine("Run --provision-database separately from other commands.");
        return 1;
    }
    return await DatabaseProvisioner.RunFromEnvironmentAsync();
}

if (DatabaseSetup.HasMigrateAndSeedFlag(args))
{
    if (args.Length != 1)
    {
        Console.Error.WriteLine("Run --migrate-and-seed separately from other commands.");
        return 1;
    }
    return await DatabaseSetup.RunFromEnvironmentAsync();
}

var validateConfigOnly = StartupConfiguration.ExtractValidateConfigFlag(args, out var builderArgs);

WebApplicationBuilder builder;
try
{
    builder = WebApplication.CreateBuilder(builderArgs);
    StartupConfiguration.AddApplicationConfiguration(builder);
}
catch (Exception error) when (error is InvalidDataException or FormatException)
{
    Console.Error.WriteLine("Invalid startup configuration. Check JSON files and command-line arguments.");
    return 1;
}

var invalidFields = StartupConfiguration.Validate(builder.Configuration);
if (invalidFields.Count > 0)
{
    Console.Error.WriteLine("Invalid or missing startup configuration fields: " + string.Join(", ", invalidFields));
    return 1;
}

if (validateConfigOnly)
{
    Console.WriteLine("Startup configuration validation succeeded.");
    return 0;
}

builder.Services.ConfigureServices(builder.Configuration);

builder.Services.ConfigureInfrastructure();

builder.Services.ConfigureCore(builder.Configuration);

var app = builder.Build();

if (!await DatabaseReadinessChecker.VerifyReadyAsync(app.Services, app.Configuration, app.Lifetime.ApplicationStopping))
{
    await app.DisposeAsync();
    return 1;
}

var localizationOptions = app.Services
    .GetRequiredService<IOptions<RequestLocalizationOptions>>().Value;

//if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/swagger/v1/swagger.json", "1.0");
        options.SwaggerEndpoint("/swagger/v2/swagger.json", "2.0");
    });
}
app.UseExceptionHandlingMiddleware();

app.UseDefaultFiles();

var provider = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider();
provider.Mappings[".apk"] = "application/vnd.android.package-archive";
app.UseStaticFiles(new StaticFileOptions
{
    ContentTypeProvider = provider
});

app.UseStaticFiles();

//app.UseCors("AllowFrontend");

app.UseCors("AllowAllOrigins");

app.UseRateLimiter();

app.UseHttpsRedirection();

app.UseRequestLocalization(localizationOptions);

app.UseAuthentication();

app.UseAuthorization();

app.UseHangfireTokenCookie();

app.UseHangfireDashboard("/dashboard", new DashboardOptions
{
    Authorization = new[] { new HangfireAuthorizationFilter() },
    AppPath = null
});

var jobScheduler = app.Services.GetRequiredService<IJobScheduler>();
jobScheduler.RegisterJobs();

app.MapControllers();

app.MapHub<DriverQueueHub>("/hubs/driver-queue");

app.MapHub<DriverDashboardHub>("/hubs/driver-dashboard");

app.MapHub<LocationTrackingHub>("/hubs/location-tracking");

app.MapHub<RouteTrackingHub>("/hubs/route-tracking");

app.Run();
return 0;
