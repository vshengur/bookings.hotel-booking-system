using BookingService.Application.Commands;
using BookingService.Application.Interfaces;
using BookingService.Application.Abstractions;
using System.Linq;
using BookingService.Domain.Aggregates.Booking;

using MediatR;

using System;
using System.Threading;
using System.Threading.Tasks;

namespace BookingService.Application.Handlers;

public class SetBookingStatusCommandHandler : IRequestHandler<SetBookingStatusCommand>
{
    private readonly IUnitOfWork _uow;

    private readonly IInventoryGateway _inventory;

    public SetBookingStatusCommandHandler(IUnitOfWork uow, IInventoryGateway inventory)
    {
        _uow = uow;
        _inventory = inventory;
    }

    public async Task Handle(SetBookingStatusCommand r, CancellationToken ct)
    {

        var booking = await _uow.Bookings.GetAsync(r.BookingId, ct)
            ?? throw new BookingNotFoundException(r.BookingId);

        booking.ValidateTransition(r.Status, r.CancelReason);

        // Apply inventory operations before persistence, so failures remain retryable.
        if (r.Status == BookingStatus.Confirmed)
        {
            foreach (var roomId in booking.Items.Select(i => i.RoomId).Distinct())
                await _inventory.ConfirmAsync(booking.Id, roomId, ct);
        }
        else if (r.Status is BookingStatus.Cancelled or BookingStatus.Failed or BookingStatus.Expired)
        {
            foreach (var roomId in booking.Items.Select(i => i.RoomId).Distinct())
                await _inventory.ReleaseAsync(booking.Id, roomId, ct);
        }
        if (booking.Status == r.Status)
            return;

        switch (r.Status)
        {
            case BookingStatus.AwaitingPayment: booking.MarkAwaitingPayment(); break;
            case BookingStatus.Reserved: booking.MarkReserved(); break;
            case BookingStatus.Confirmed: booking.MarkConfirmed(); break;
            case BookingStatus.Cancelled: booking.MarkCancelled(r.CancelReason!); break;
            case BookingStatus.Failed: booking.MarkFailed(); break;
            case BookingStatus.Expired: booking.MarkExpired(); break;
        }
        await _uow.Bookings.UpsertAsync(booking, ct);
        await _uow.SaveChangesAsync(ct);
    }
}
