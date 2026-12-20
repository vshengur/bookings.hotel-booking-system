using BookingService.Application.Abstractions;

using System;
using System.Threading;
using System.Threading.Tasks;

namespace BookingService.Infrastructure.Adapters.Simulated;

public class InventoryGatewaySimulated : IInventoryGateway
{
    public Task CheckAvailabilityAsync(long roomId, DateOnly checkIn, DateOnly checkOut, CancellationToken ct)
        => Task.CompletedTask;

    public Task ReserveAsync(Guid bookingId, long roomId, DateOnly checkIn, DateOnly checkOut, DateTime deadlineUtc, CancellationToken ct)
        => Task.CompletedTask;

    public Task ReleaseAsync(Guid bookingId, long roomId, CancellationToken ct)
        => Task.CompletedTask;

    public Task ConfirmAsync(Guid bookingId, long roomId, CancellationToken ct)
        => Task.CompletedTask;
}
