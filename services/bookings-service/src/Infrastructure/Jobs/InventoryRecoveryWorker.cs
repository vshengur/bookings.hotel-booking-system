using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BookingService.Application.Commands;
using BookingService.Domain.Aggregates.Booking;
using BookingService.Infrastructure.Adapters;
using BookingService.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BookingService.Infrastructure.Jobs;

public sealed class InventoryRecoveryWorker(IServiceScopeFactory scopes, ILogger<InventoryRecoveryWorker> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        do
        {
            try { await RecoverDueAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex) { log.LogError(ex, "Cannot scan pending inventory transitions"); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task RecoverDueAsync(CancellationToken ct)
    {
        await using var scan = scopes.CreateAsyncScope();
        var db = scan.ServiceProvider.GetRequiredService<BookingDbContext>();
        // Claim briefly and commit before network I/O. A dead worker cannot
        // strand a claim. Replays recheck the target under the booking lock.
        var rows = await db.Database.SqlQueryRaw<PendingTransition>("""
            WITH due AS (
                SELECT booking_id FROM pending_inventory_transitions
                WHERE retry_at <= now() ORDER BY retry_at LIMIT 16 FOR UPDATE SKIP LOCKED
            )
            UPDATE pending_inventory_transitions p
            SET attempts = attempts + 1,
                retry_at = now() + make_interval(secs => least(300, 10 * (1 << least(attempts, 5))))
            FROM due WHERE p.booking_id = due.booking_id
            RETURNING p.booking_id, p.target, p.reason, p.attempts
            """).ToListAsync(ct);

        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var sender = scope.ServiceProvider.GetRequiredService<ISender>();
                await sender.Send(new SetBookingStatusCommand(row.BookingId, Enum.Parse<BookingStatus>(row.Target), row.Reason)
                    { ResumeOnly = true }, ct);
                log.LogInformation("Processed inventory retry {Attempt} for {BookingId} ({Target})",
                    row.Attempts, row.BookingId, row.Target);
            }
            catch (HoldUnavailableException) when (row.Target == nameof(BookingStatus.Confirmed))
            {
                // A multi-room confirmation can lose one hold before recovery.
                // Persist the compensation first. Never cancel a concurrent success.
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE pending_inventory_transitions
                    SET target = 'Cancelled', reason = 'Room hold expired before confirmation', pms_number = NULL,
                        retry_at = now(), attempts = 0
                    WHERE booking_id = {row.BookingId} AND target = 'Confirmed'
                    """, ct);
                log.LogWarning("Scheduling release of partially confirmed booking {BookingId}", row.BookingId);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogWarning(ex, "Inventory retry {Attempt} failed for {BookingId} ({Target})",
                    row.Attempts, row.BookingId, row.Target);
            }
        }
    }

    private sealed record PendingTransition(Guid BookingId, string Target, string? Reason, int Attempts);
}
