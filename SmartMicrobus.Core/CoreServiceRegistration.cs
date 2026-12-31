using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using SmartMicrobus.Core.Domain.Options;
using SmartMicrobus.Core.Enums;
using SmartMicrobus.Core.Helper;
using SmartMicrobus.Core.RepositoryContracts;
using SmartMicrobus.Core.ServiceContracts.Account;
using SmartMicrobus.Core.ServiceContracts.Common;
using SmartMicrobus.Core.ServiceContracts.Driver;
using SmartMicrobus.Core.ServiceContracts.Drivers;
using SmartMicrobus.Core.ServiceContracts.Report;
using SmartMicrobus.Core.ServiceContracts.Manager;
using SmartMicrobus.Core.ServiceContracts.Route;
using SmartMicrobus.Core.ServiceContracts.Staff;
using SmartMicrobus.Core.ServiceContracts.Stations;
using SmartMicrobus.Core.Services.Account;
using SmartMicrobus.Core.Services.Common;
using SmartMicrobus.Core.Services.Drivers;
using SmartMicrobus.Core.Services.Route;
using SmartMicrobus.Core.Services.Staff;
using SmartMicrobus.Core.Services.Stations;
using SmartMicrobus.Core.ServiceContracts.Admin;
using SmartMicrobus.Core.Services.Admin;
using System.IdentityModel.Tokens.Jwt;
using System.Text.Json;
using SmartMicrobus.Core.Services.Manager;
using SmartMicrobus.Core.Services.Report;
using SmartMicrobus.Core.ServiceContracts.Microbus;
using SmartMicrobus.Core.Services.Microbus;
using SmartMicrobus.Core.BackgroundJobs.Interfaces;
using SmartMicrobus.Core.BackgroundJobs.Jobs;
using SmartMicrobus.Core.BackgroundJobs.Schedulers;

namespace SmartMicrobus.Core
{
    public static class CoreServiceRegistration
    {
        public static IServiceCollection ConfigureCore(this IServiceCollection services, IConfiguration configuration)
        {
            services.AddAutoMapper(cfg =>
            {
                var licenseKey = configuration["AutoMapper:LicenseKey"];
                if (!string.IsNullOrWhiteSpace(licenseKey))
                {
                    cfg.LicenseKey = licenseKey;
                }
            }, typeof(CoreServiceRegistration).Assembly);

            services.TryAddSingleton(TimeProvider.System);
            services.AddScoped<IAuthSessionValidator, AuthSessionValidator>();

            services.AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
            }).AddJwtBearer();

            services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
                .Configure<TimeProvider>((options, timeProvider) =>
                {
                    options.TimeProvider = timeProvider;
                    options.TokenValidationParameters = AuthTokenHelper.CreateTokenValidationParameters(
                        configuration,
                        validateLifetime: true,
                        timeProvider: timeProvider);
                    options.Events = new JwtBearerEvents
                    {
                        OnMessageReceived = context =>
                        {
                            var accessToken = context.Request.Query["access_token"];

                            var path = context.HttpContext.Request.Path;

                            if (!string.IsNullOrEmpty(accessToken) &&
                                path.StartsWithSegments("/hubs"))
                            {
                                context.Token = accessToken;
                            }

                            if (path.StartsWithSegments("/dashboard"))
                            {
                                var token = context.Request.Query["token"].FirstOrDefault();
                                if (string.IsNullOrEmpty(token))
                                {
                                    token = context.Request.Cookies["hangfire_token"];
                                }
                                if (!string.IsNullOrEmpty(token))
                                {
                                    context.Token = token;
                                }
                            }

                            return Task.CompletedTask;
                        },

                        OnTokenValidated = async context =>
                        {
                            var alg = context.SecurityToken switch
                            {
                                JsonWebToken jsonWebToken =>
                                    string.IsNullOrEmpty(jsonWebToken.Enc) ? jsonWebToken.Alg : null,
                                JwtSecurityToken jwtSecurityToken =>
                                    string.IsNullOrEmpty(jwtSecurityToken.Header.Enc) ? jwtSecurityToken.Header.Alg : null,
                                _ => null
                            };

                            if (!string.Equals(alg, SecurityAlgorithms.HmacSha256, StringComparison.Ordinal) ||
                                context.Principal is null)
                            {
                                ClearHangfireTokenCookieIfNeeded(context.HttpContext);
                                context.Fail("Invalid authentication token.");
                                return;
                            }

                            var sessionValidator = context.HttpContext.RequestServices
                                .GetRequiredService<IAuthSessionValidator>();

                            if (!await sessionValidator.IsValidAsync(context.Principal))
                            {
                                ClearHangfireTokenCookieIfNeeded(context.HttpContext);
                                context.Fail("Authentication session is no longer valid.");
                            }
                        },

                        OnAuthenticationFailed = context =>
                        {
                            ClearHangfireTokenCookieIfNeeded(context.HttpContext);
                            return Task.CompletedTask;
                        },

                        OnChallenge = context =>
                        {
                            context.HandleResponse();
                            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                            context.Response.ContentType = "application/json";

                            var result = JsonSerializer.Serialize(
                                ApiResponseFactory.Unauthorized("You are not authorized.")
                            );

                            return context.Response.WriteAsync(result);
                        }
                    };
                });

            services.AddAuthorization(options =>
            {
                options.AddPolicy(nameof(UserRole.Admin), policy =>
                    policy.RequireRole(nameof(UserRole.Admin)));

                options.AddPolicy(nameof(UserRole.Driver), policy =>
                    policy.RequireRole(nameof(UserRole.Driver)));

                options.AddPolicy(nameof(UserRole.Passenger), policy =>
                    policy.RequireRole(nameof(UserRole.Passenger)));

                options.AddPolicy(nameof(UserRole.Staff), policy =>
                    policy.RequireRole(nameof(UserRole.Staff)));

                options.AddPolicy(nameof(UserRole.Manager), policy =>
                    policy.RequireRole(nameof(UserRole.Manager)));

                options.AddPolicy("NotAuthorized", policy =>
                {
                    policy.RequireAssertion(context =>
                    {
                        return !context.User.Identity.IsAuthenticated;
                    });
                });
            });
            services.Configure<WhatsAppSettings>(configuration.GetSection("WhatsAppSettings"));
            services.Configure<CustomWhatsAppSettings>(configuration.GetSection("CustomWhatsApp"));
            services.AddHttpClient<IWhatsAppService, WhatsAppService>();
            services.AddSingleton<IImageService, ImageService>();
            services.AddScoped<IJwtService, JwtService>();
            services.AddScoped<IAuthService, AuthService>();
            services.AddScoped<AccountActivationService>();
            services.AddScoped<IOtpService, OtpService>();
            services.AddScoped<IDriverService, DriverService>();
            services.AddScoped<IStaffService, StaffService>();
            services.AddScoped<IQrTokenService, QrTokenService>();
            services.AddScoped<IRoutesService, RoutesService>();
            services.AddScoped<IFavoriteRouteService, FavoriteRouteService>();
            services.AddScoped<IReportService, ReportService>();
            services.AddScoped<ITripService, TripService>();
            services.AddScoped<ITripReviewService, TripReviewService>();
            services.AddScoped<DriverDashboardRealtimeService>();
            services.AddScoped<IOsrmRouteService, OsrmRouteService>();
            services.AddScoped<IStationsService, StationsService>();
            services.AddScoped<IManagerService, ManagerService>();
            services.AddScoped<ICustomWhatsAppService, CustomWhatsAppService>();
            services.AddScoped<IAdminService, AdminService>();
            services.AddScoped<IMicrobusService, MicrobusService>();

            // Location tracking services
            services.AddScoped<ILocationTrackingService, LocationTrackingService>();

            // Background jobs
            services.AddScoped<ResetDailyQueueJob>();
            services.AddSingleton<IJobScheduler, HangfireJobScheduler>();       
            return services;
        }

        private static void ClearHangfireTokenCookieIfNeeded(HttpContext httpContext)
        {
            if (httpContext.Request.Path.StartsWithSegments("/dashboard") &&
                httpContext.Request.Cookies.ContainsKey("hangfire_token"))
            {
                httpContext.Response.Cookies.Delete("hangfire_token",
                    new CookieOptions { Path = "/dashboard" });
            }
        }
    }
}
