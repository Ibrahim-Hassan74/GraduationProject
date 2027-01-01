namespace SmartMicrobus.API.Hubs;

/// <summary>Maps public and authenticated transit hubs.</summary>
public static class TransitHubEndpoints
{
    /// <summary>Closes protected connections when their bearer token expires.</summary>
    public static void MapTransitHubs(this IEndpointRouteBuilder routes)
    {
        routes.MapHub<DriverQueueHub>("/hubs/driver-queue", options => options.CloseOnAuthenticationExpiration = true);
        routes.MapHub<DriverDashboardHub>("/hubs/driver-dashboard", options => options.CloseOnAuthenticationExpiration = true);
        routes.MapHub<LocationTrackingHub>("/hubs/location-tracking", options => options.CloseOnAuthenticationExpiration = true);
        routes.MapHub<RouteTrackingHub>("/hubs/route-tracking");
    }
}
