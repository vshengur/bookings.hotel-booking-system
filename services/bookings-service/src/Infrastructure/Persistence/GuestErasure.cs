using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BookingService.Application.Abstractions;
using BookingService.Domain.Aggregates.Booking;
using Microsoft.EntityFrameworkCore;

namespace BookingService.Infrastructure.Persistence;

public enum ClosureResult { Complete, ActiveBooking, UnsettledPayment, Unavailable }

public sealed class GuestErasure(BookingDbContext db, IGuestSpending spending)
{
    // A lost DELETE response must never trigger a fresh closure after check-out.
    // Wait for an in-flight closure before reading the committed marker.
    public async Task<bool> IsClosedAsync(Guid owner, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var open = await LockForCreationAsync(db, owner, ct);
        await tx.CommitAsync(ct);
        return !open;
    }

    // Shared locks permit independent creates. Closure waits for their final commits
    // and keeps late requests (including administrator requests) from reopening the account.
    internal static async Task<bool> LockForCreationAsync(BookingDbContext db, Guid owner, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock_shared(hashtextextended({owner}::text, 1))", ct);
        return !await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM closed_guests WHERE subject_hash=sha256(uuid_send({owner}))) AS "Value"
            """).SingleAsync(ct);
    }

    public async Task<ClosureResult> CloseAsync(Guid owner, DateOnly today, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({owner}::text, 1))", ct);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT id FROM bookings WHERE guest_id={owner} ORDER BY id FOR UPDATE", ct);
        var rows = await db.Bookings.AsNoTracking().Where(b => b.GuestId == owner)
            .Select(b => new { b.Id, b.Status, b.CheckOutDate, b.CheckedInAtUtc, b.CheckedOutAtUtc }).ToListAsync(ct);
        if (rows.Any(b => b.Status switch {
            BookingStatus.Cancelled or BookingStatus.Failed or BookingStatus.Expired => false,
            BookingStatus.Confirmed => b.CheckOutDate > today || (b.CheckedInAtUtc != null && b.CheckedOutAtUtc == null),
            _ => true
        }) || await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM pending_inventory_transitions t JOIN bookings b ON b.id=t.booking_id
                          WHERE b.guest_id={owner}) AS "Value"
            """).SingleAsync(ct)) return ClosureResult.ActiveBooking;

        var stays = rows.ToDictionary(b => b.Id, b => b.Status);
        var payments = await spending.GetPaymentsAsync(stays.Keys.ToArray(), ct);
        if (payments == null) return ClosureResult.Unavailable;
        foreach (var payment in payments)
        {
            if (!stays.Remove(payment.BookingId, out var status)) return ClosureResult.Unavailable;
            if (status == BookingStatus.Confirmed ? payment.Status != "succeeded"
                : payment.Status is not ("cancelled" or "failed" or "refunded"))
                return ClosureResult.UnsettledPayment;
        }
        if (stays.ContainsValue(BookingStatus.Confirmed)) return ClosureResult.UnsettledPayment;

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO closed_guests VALUES (sha256(uuid_send({owner}))) ON CONFLICT DO NOTHING;
            DELETE FROM booking_notifications WHERE guest_id={owner};
            UPDATE bookings SET guest_id=gen_random_uuid() WHERE guest_id={owner};
            """, ct);
        await tx.CommitAsync(ct);
        return ClosureResult.Complete;
    }
}
