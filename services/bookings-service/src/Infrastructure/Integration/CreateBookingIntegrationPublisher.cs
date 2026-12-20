using Bookings.Contracts;

using BookingService.Application.Events;

using MassTransit;

using MediatR;

using System.Threading;
using System.Threading.Tasks;

namespace BookingService.Infrastructure.Integration;

/// <summary>
/// Translates internal app event to external bus contract to trigger the saga.
/// </summary>
public class CreateBookingIntegrationPublisher : INotificationHandler<BookingInitiated>
{
    private readonly IPublishEndpoint _bus;

    public CreateBookingIntegrationPublisher(IPublishEndpoint bus) =>
        _bus = bus;

    public Task Handle(BookingInitiated n, CancellationToken ct)
        => _bus.Publish(new CreateBooking(n.BookingId), ct);
}
