using Bookings.Common.ValueObjects;

using BookingService.Domain.Aggregates.Booking;

using MediatR;

using System;
using System.Collections.Generic;

namespace BookingService.Application.Commands;

public record CreateBookingCommand(
    Guid BookingId,
    Guid GuestId,
    DateOnly CheckIn,
    DateOnly CheckOut,
    IReadOnlyCollection<CreateBookingItem> Items,
    string? PromoCode) : IRequest, IBookingCommand;

public record CreateBookingItem(long RoomId, int Adults, int Children, int Nights, Money PricePerNight, decimal[]? NightlyAmounts = null);
