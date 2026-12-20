using BookingService.Domain.Aggregates.Booking;

using MediatR;

using System;

namespace BookingService.Application.Commands;

public record SetBookingStatusCommand(Guid BookingId, BookingStatus Status, string? CancelReason = null) : IRequest, IBookingCommand
{
    // Recovery never starts a new transition from an old queue snapshot.
    public bool ResumeOnly { get; init; }
    public string? PmsNumber { get; init; }
}
