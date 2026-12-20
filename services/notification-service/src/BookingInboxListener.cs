using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace NotificationService.Hubs;

public sealed class BookingInboxListener(NpgsqlDataSource db, IHubContext<BookingHub> hub,
    ILogger<BookingInboxListener> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var connection = await db.OpenConnectionAsync(stoppingToken);
                var changed = new HashSet<Guid>();
                connection.Notification += (_, e) =>
                {
                    if (e.Channel == "booking_inbox" && Guid.TryParse(e.Payload, out var id)) changed.Add(id);
                };
                await using var listen = new NpgsqlCommand("LISTEN booking_inbox", connection);
                await listen.ExecuteNonQueryAsync(stoppingToken);
                while (!stoppingToken.IsCancellationRequested)
                {
                    // WaitAsync processes the notification callbacks synchronously.
                    if (changed.Count == 0) await connection.WaitAsync(stoppingToken);
                    foreach (var id in changed)
                        await hub.Clients.User(id.ToString()).SendAsync("BookingInboxChanged", stoppingToken);
                    changed.Clear();
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Booking notification listener disconnected. Retrying in 5 seconds");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }
}
