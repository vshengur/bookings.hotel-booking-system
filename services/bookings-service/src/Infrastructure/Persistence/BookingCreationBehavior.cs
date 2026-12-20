using System.Threading;
using System.Threading.Tasks;
using Bookings.Common.Exceptions;
using BookingService.Application.Commands;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BookingService.Infrastructure.Persistence;

public sealed class BookingCreationBehavior(BookingDbContext db)
    : IPipelineBehavior<CreateBookingCommand, Unit>
{
    public async Task<Unit> Handle(CreateBookingCommand request, RequestHandlerDelegate<Unit> next, CancellationToken ct)
    {
        // There is no booking row to lock yet. Serialize by client-supplied ID
        // before acquiring inventory, including compensation on a failed save.
        await using var transaction = db.Database.CurrentTransaction == null
            ? await db.Database.BeginTransactionAsync(ct) : null;
        if (!await GuestErasure.LockForCreationAsync(db, request.GuestId, ct))
            throw new BusinessRuleException("Guest account is closed.");
        var id = request.BookingId;
        var acquired = await db.Database.SqlQuery<bool>($"""
            SELECT pg_try_advisory_xact_lock(hashtextextended({id}::text, 0)) AS "Value"
            """).SingleAsync(ct);
        if (!acquired || await db.Bookings.AnyAsync(b => b.Id == id, ct))
            throw new BusinessRuleException("Booking ID is already in use.");

        var result = await next(ct);
        if (transaction != null) await transaction.CommitAsync(ct);
        return result;
    }
}
