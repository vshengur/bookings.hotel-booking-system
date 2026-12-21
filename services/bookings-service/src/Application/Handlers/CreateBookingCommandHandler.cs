
using BookingService.Application.Commands;
using BookingService.Application.Abstractions;
using BookingService.Application.Events;
using BookingService.Application.Interfaces;
using BookingService.Domain.Patterns;
using BookingService.Domain.Aggregates.Booking;

using MediatR;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BookingService.Application.Handlers;

public class CreateBookingCommandHandler : IRequestHandler<CreateBookingCommand>
{
    private readonly IInventoryGateway _inventoryGateway;
    private readonly IUnitOfWork _uow;
    private readonly IPublisher _publisher;
    private readonly HoldPeriod _hold;

    public CreateBookingCommandHandler(
        IInventoryGateway inventoryGateway,
        IUnitOfWork uow,
        IPublisher publisher, HoldPeriod hold)
    {
        _inventoryGateway = inventoryGateway;
        _uow = uow;
        _publisher = publisher;
        _hold = hold;
    }

    async Task IRequestHandler<CreateBookingCommand>.Handle(CreateBookingCommand request, CancellationToken ct)
    {
        var booking = new BookingBuilder()
            .WithId(request.BookingId)
            .ForGuest(request.GuestId)
            .InPeriod(request.CheckIn, request.CheckOut)
            .Build(_hold);

        foreach (var i in request.Items)
            booking.AddLineItem(i.RoomId, i.Adults, i.Children, i.Nights, i.PricePerNight, i.NightlyAmounts);

        foreach (var roomId in request.Items.Select(item => item.RoomId).Distinct())
            await _inventoryGateway.CheckAvailabilityAsync(roomId, request.CheckIn, request.CheckOut, ct);

        var roomIds = booking.Items.Select(i => i.RoomId).Distinct().OrderBy(id => id).ToArray();
        try
        {
            // The availability read is advisory; acquiring the hold is the atomic decision.
            foreach (var roomId in roomIds)
                await _inventoryGateway.ReserveAsync(booking.Id, roomId, booking.CheckInDate, booking.CheckOutDate, booking.PaymentDeadlineUtc, ct);
            await _uow.Bookings.AddAsync(booking, ct);
            // The scoped publish endpoint stages the saga trigger in the EF bus
            // outbox. Both the booking and the trigger commit in one save.
            await _publisher.Publish(new BookingInitiated(request.BookingId), ct);
            await _uow.SaveChangesAsync(ct);
        }
        catch
        {
            // Include the failed request: a transport timeout may follow a successful hold.
            await Task.WhenAll(roomIds.Select(roomId =>
                _inventoryGateway.ReleaseAsync(booking.Id, roomId, CancellationToken.None)));
            throw;
        }

    }

}
