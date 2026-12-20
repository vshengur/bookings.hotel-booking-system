using System;

using BookingService.Domain.Aggregates.Booking;

namespace BookingService.Application.DTOs;

public record BookingDto
{
    public Guid Id { get; init; }
    public long RoomId { get; init; }
    public Guid GuestId { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? GuestContact { get; init; }
    public DateOnly CheckIn { get; init; }
    public DateOnly CheckOut { get; init; }
    public string TotalPrice { get; init; } = default!;
    public BookingStatus Status { get; init; }
    public DateTime CreatedAt { get; init; }
    /// <summary>UTC deadline for payment. Null if the booking is no longer awaiting payment.</summary>
    public DateTime? PaymentExpiresAt { get; init; }
}
