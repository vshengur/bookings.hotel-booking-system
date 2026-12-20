using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;

namespace NotificationService.Hubs;

// Only server code may publish updates via Clients.User(guestId).
public class BookingHub : Hub
{
    public override Task OnConnectedAsync()
    {
        var connection = Context;
        var now = DateTimeOffset.UtcNow;
        if (!long.TryParse(connection.User?.FindFirst("exp")?.Value, out var exp) ||
            exp <= now.ToUnixTimeSeconds() || exp > now.AddMilliseconds(uint.MaxValue - 1).ToUnixTimeSeconds())
        {
            connection.Abort();
            return Task.CompletedTask;
        }
        // WebSocket connections otherwise outlive the bearer token.
        var expiry = new Timer(_ => connection.Abort(), null,
            DateTimeOffset.FromUnixTimeSeconds(exp) - now, Timeout.InfiniteTimeSpan);
        connection.ConnectionAborted.Register(expiry.Dispose);
        return base.OnConnectedAsync();
    }
}
