using Bookings.Contracts;

using BookingService.Application.Abstractions;

using Hangfire;
using MassTransit;

using System;
using System.Threading;
using System.Threading.Tasks;

namespace BookingService.Infrastructure.Adapters.Simulated;


public class PmsGatewaySimulated(IBackgroundJobClient jobs, IBus bus) : IPmsGateway
{
    public Task RequestConfirmationAsync(Guid bookingId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // Persist the delay before acknowledging payment. Hangfire supplies a
        // fresh cancellation token and retries failed publishes after restart.
        jobs.Schedule<PmsGatewaySimulated>(
            job => job.PublishConfirmationAsync(bookingId, CancellationToken.None), TimeSpan.FromSeconds(5));
        return Task.CompletedTask;
    }

    public Task PublishConfirmationAsync(Guid bookingId, CancellationToken ct) =>
        bus.Publish(new PmsConfirmed(bookingId, $"PMS-{bookingId:N}"), ct);
}
