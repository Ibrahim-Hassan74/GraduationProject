using Microsoft.AspNetCore.SignalR;
using SmartMicrobus.Core.ServiceContracts.Common;
using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Claims;

namespace SmartMicrobus.API.Realtime;

/// <summary>Tracks protected group memberships and validates calls and passive delivery on this API instance.</summary>
public sealed class ProtectedHubSessions(
    IServiceScopeFactory scopes,
    TimeProvider clock,
    ILogger<ProtectedHubSessions> logger) : BackgroundService, IHubFilter
{
    private sealed record Session(Type Hub, HubCallerContext Caller)
    {
        public ConcurrentDictionary<string, byte> Groups { get; } = new(StringComparer.Ordinal);
    }

    private readonly ConcurrentDictionary<string, Session> _connections = new();

    /// <inheritdoc/>
    public async Task OnConnectedAsync(HubLifetimeContext context, Func<HubLifetimeContext, Task> next)
    {
        var caller = context.Context;
        _connections[caller.ConnectionId] = new Session(context.Hub.GetType(), caller);
        try
        {
            await next(context);
        }
        catch
        {
            _connections.TryRemove(caller.ConnectionId, out _);
            throw;
        }
    }

    /// <inheritdoc/>
    public Task OnDisconnectedAsync(HubLifetimeContext context, Exception? error,
        Func<HubLifetimeContext, Exception?, Task> next)
    {
        _connections.TryRemove(context.Context.ConnectionId, out _);
        return next(context, error);
    }

    /// <inheritdoc/>
    public async ValueTask<object?> InvokeMethodAsync(HubInvocationContext context,
        Func<HubInvocationContext, ValueTask<object?>> next)
    {
        if (!_connections.TryGetValue(context.Context.ConnectionId, out var session) ||
            !await ValidateAsync(session))
            throw new HubException("Session expired.");

        return await next(context);
    }

    /// <summary>Subscribes a connected caller to a protected group.</summary>
    public void Join(HubCallerContext caller, string group)
    {
        if (!_connections.TryGetValue(caller.ConnectionId, out var session))
            throw new HubException("Session expired.");
        session.Groups.TryAdd(group, 0);
    }

    /// <summary>Removes the caller from a protected group.</summary>
    public void Leave(HubCallerContext caller, string group)
    {
        if (_connections.TryGetValue(caller.ConnectionId, out var session))
            session.Groups.TryRemove(group, out _);
    }

    /// <summary>Checks each subscriber's current account before sending a private event.</summary>
    public async Task SendAsync<THub>(IHubContext<THub> hub, string group, string method, object payload,
        Func<ClaimsPrincipal, bool>? canReceive = null)
        where THub : Hub
    {
        foreach (var session in _connections.Values)
        {
            if (session.Hub != typeof(THub) || !session.Groups.ContainsKey(group))
                continue;

            if (await ValidateAsync(session) && session.Groups.ContainsKey(group) &&
                (canReceive is null || canReceive(session.Caller.User!)))
                await hub.Clients.Client(session.Caller.ConnectionId).SendAsync(method, payload);
        }
    }

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Disconnect idle sessions even if no messages are being sent.
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            foreach (var session in _connections.Values)
            {
                if (stoppingToken.IsCancellationRequested) return;
                await ValidateAsync(session);
            }
        }
    }

    private async Task<bool> ValidateAsync(Session session)
    {
        var caller = session.Caller;
        var principal = caller.User;
        try
        {
            if (principal?.Identity?.IsAuthenticated == true &&
                long.TryParse(principal.FindFirst("exp")?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var expiry) &&
                clock.GetUtcNow().ToUnixTimeSeconds() < expiry)
            {
                await using var scope = scopes.CreateAsyncScope();
                var validator = scope.ServiceProvider.GetRequiredService<IAuthSessionValidator>();
                if (await validator.IsValidAsync(principal) && !caller.ConnectionAborted.IsCancellationRequested)
                    return true;
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning("Closing a hub session after a failed account check ({ErrorType}).", ex.GetType().Name);
        }

        if (_connections.TryRemove(caller.ConnectionId, out _))
        {
            session.Groups.Clear();
            caller.Abort();
        }
        return false;
    }
}
