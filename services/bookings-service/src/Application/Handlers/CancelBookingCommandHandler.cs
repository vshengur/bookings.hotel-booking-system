
using BookingService.Application.Commands;
using BookingService.Application.Interfaces;
using BookingService.Domain.Aggregates.Booking;

using MediatR;

using System;
using System.Threading;
using System.Threading.Tasks;

namespace BookingService.Application.Handlers;

public class CancelBookingCommandHandler : IRequestHandler<CancelBookingCommand>
{
    private readonly IUnitOfWork _uow;
    private readonly ISender _sender;

    public CancelBookingCommandHandler(IUnitOfWork uow, ISender sender)
    {
        _uow = uow;
        _sender = sender;
    }

    public async Task Handle(CancelBookingCommand request, CancellationToken cancellationToken)
    {
        var booking = await _uow.Bookings.GetAsync(request.BookingId, cancellationToken)
            ?? throw new BookingNotFoundException(request.BookingId);

        booking.ValidateCancellationRequest(request.Reason);

        // The durable cancellation event closes or refunds the intent based on
        // its actual outcome, even if payment finishes while this command waits.
        await _sender.Send(
            new SetBookingStatusCommand(request.BookingId, BookingStatus.Cancelled, request.Reason),
            cancellationToken);
    }
}
