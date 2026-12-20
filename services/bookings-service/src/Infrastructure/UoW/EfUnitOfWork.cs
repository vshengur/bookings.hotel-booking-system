using System.Linq;
using Bookings.Contracts;
using BookingService.Domain.Events;
using MassTransit;
using BookingService.Application.Interfaces;
using BookingService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

using System.Threading;
using System.Threading.Tasks;

namespace BookingService.Infrastructure.UoW;

public class EfUnitOfWork : IUnitOfWork
{
    private readonly BookingDbContext _db;
    private readonly IPublishEndpoint _publisher;
    private readonly ISendEndpointProvider _sender;
    public EfUnitOfWork(BookingDbContext db,
                        IBookingRepository bookings, IPublishEndpoint publisher, ISendEndpointProvider sender)
    {
        _db = db;
        _publisher = publisher;
        _sender = sender;
        Bookings = bookings;
    }

    public IBookingRepository Bookings { get; }

    public async Task SaveChangesAsync(CancellationToken ct = default)
    {
        // The scoped MassTransit bus outbox uses the same DbContext and transaction.
        foreach (var booking in _db.Bookings.Local.Where(b => b.DomainEvents.Any(e =>
                     e is BookingCreatedDomainEvent or BookingReservedDomainEvent
                         or BookingConfirmedDomainEvent or BookingCancelledDomainEvent
                         or BookingExpiredDomainEvent or BookingFailedDomainEvent)).ToArray())
        {
            // Address the durable queue explicitly. Outbox dispatch may precede the first consumer startup.
            var endpoint = await _sender.GetSendEndpoint(new System.Uri("queue:" + BookingStatusChangedV1.Queue));
            // The locked intent survives a crash or redelivery. Always use the first accepted
            // confirmation, including when the worker resumes without the original PMS message.
            var pmsNumber = booking.DomainEvents.Any(e => e is BookingConfirmedDomainEvent)
                ? await _db.Database.SqlQuery<string?>($"""
                    SELECT pms_number AS "Value" FROM pending_inventory_transitions
                    WHERE booking_id = {booking.Id} AND target = 'Confirmed'
                    """).SingleOrDefaultAsync(ct)
                : null;
            await endpoint.Send(new BookingStatusChangedV1(System.Guid.NewGuid(), booking.Id,
                booking.GuestId, booking.Status.ToString(), booking.CheckInDate, booking.CheckOutDate,
                System.DateTime.UtcNow, pmsNumber), ct);
        }

        var cancellations = _db.Bookings.Local.SelectMany(b => b.DomainEvents)
            .OfType<BookingCancelledDomainEvent>().ToArray();
        foreach (var e in cancellations)
            await _publisher.Publish(new BookingCancellationRecorded(e.BookingId), ct);
        await _db.SaveChangesAsync(ct);
    }
}

public record BookingCancellationRecorded(System.Guid BookingId);
