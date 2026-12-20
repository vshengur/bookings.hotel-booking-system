using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BookingService.Application.Commands;
using BookingService.Application.Interfaces;
using BookingService.Domain.Aggregates.Booking;
using Bookings.Common.Exceptions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BookingService.Infrastructure.Persistence;

// Serialize writers before any inventory call. An xmin conflict after releasing
// the room would be too late to keep the two services consistent.
public sealed class BookingTransitionBehavior(BookingDbContext db)
    : IPipelineBehavior<SetBookingStatusCommand, Unit>
{
    public async Task<Unit> Handle(SetBookingStatusCommand request, RequestHandlerDelegate<Unit> next, CancellationToken ct)
    {
        var id = request.BookingId;
        var target = request.Status.ToString();
        var inventory = request.Status is BookingStatus.Confirmed or BookingStatus.Cancelled
            or BookingStatus.Failed or BookingStatus.Expired;
        if (inventory && !request.ResumeOnly)
        {
            // Commit intent before the first remote call. Never persist a request
            // rejected by the domain or replace a release with a confirmation.
            await using var prepare = await db.Database.BeginTransactionAsync(ct);
            var current = await LockAndRefresh(id, ct);
            current.ValidateTransition(request.Status, request.CancelReason);
            if (current.Status == request.Status) return Unit.Value;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO pending_inventory_transitions (booking_id, target, reason, pms_number)
                VALUES ({id}, {target}, {request.CancelReason}, {(request.Status == BookingStatus.Confirmed ? request.PmsNumber : null)})
                ON CONFLICT (booking_id) DO UPDATE SET target = EXCLUDED.target,
                    reason = EXCLUDED.reason, pms_number = NULL, attempts = 0, retry_at = now() + interval '10 seconds'
                WHERE pending_inventory_transitions.target = 'Confirmed' AND EXCLUDED.target = 'Cancelled'
                """, ct);
            await prepare.CommitAsync(ct);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var booking = await LockAndRefresh(id, ct);
        var pending = await db.Database.SqlQuery<string>($"""
            SELECT target AS "Value" FROM pending_inventory_transitions WHERE booking_id = {id} FOR UPDATE
            """).SingleOrDefaultAsync(ct);
        if (request.ResumeOnly && pending != target) return Unit.Value;
        if (pending != null && pending != target)
        {
            if (pending == "Cancelled") throw new BookingAlreadyCancelledException();
            throw new BusinessRuleException("Another inventory transition is in progress.");
        }
        if (inventory && pending == null)
        {
            // A concurrent writer completed this operation or superseded it.
            booking.ValidateTransition(request.Status, request.CancelReason);
            if (booking.Status == request.Status) return Unit.Value;
            throw new BusinessRuleException("Inventory transition was superseded.");
        }
        var result = await next(ct);
        if (inventory)
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM pending_inventory_transitions WHERE booking_id = {id} AND target = {target}", ct);
        }
        await transaction.CommitAsync(ct);
        return result;
    }

    private async Task<Booking> LockAndRefresh(Guid id, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT id FROM bookings WHERE id = {id} FOR UPDATE", ct);

        // Ownership checks can have loaded this row before another writer committed.
        var tracked = db.Bookings.Local.SingleOrDefault(x => x.Id == id);
        if (tracked != null) await db.Entry(tracked).ReloadAsync(ct);
        return await db.Bookings.FindAsync([id], ct) ?? throw new BookingNotFoundException(id);
    }
}
