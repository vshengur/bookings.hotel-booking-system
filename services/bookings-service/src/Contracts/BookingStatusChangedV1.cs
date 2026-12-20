namespace Bookings.Contracts;

// The event contains no guest email, cancellation reason or payment details.
public sealed record BookingStatusChangedV1(Guid EventId, Guid BookingId, Guid GuestId,
    string Status, DateOnly CheckIn, DateOnly CheckOut, DateTime OccurredAt, string? PmsNumber = null)
{
    public const string Queue = "booking-status-notifications-v1";
}
