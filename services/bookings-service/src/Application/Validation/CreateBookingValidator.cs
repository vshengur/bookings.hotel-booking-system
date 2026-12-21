using System;
using Bookings.Common.Exceptions;
using BookingService.Application.Commands;
using BookingService.Domain.Aggregates.Booking;

namespace BookingService.Application.Validation;

public sealed class CreateBookingValidator(TimeProvider clock) : IRequestValidator<CreateBookingCommand>
{
    public void Validate(CreateBookingCommand request)
    {
        if (request.GuestId == Guid.Empty) throw new InputValidationException("Guest id required");
        if (request.CheckIn >= request.CheckOut) throw new InputValidationException("Check-out must be after check-in");
        if (request.CheckIn < DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime.Date))
            throw new InputValidationException("Check-in date cannot be in the past");

        if (request.Items is null || request.Items.Count == 0)
            throw new InputValidationException("Booking must contain at least one room");

        foreach (var item in request.Items)
        {
            if (item is null || item.PricePerNight is null) throw new InputValidationException("Room and price are required");
            if (item.RoomId <= 0 || item.Adults < 0 || item.Children < 0 || (item.Adults == 0 && item.Children == 0) || item.Nights <= 0) throw new InputValidationException("Invalid room or guest details");
            if (item.Nights != request.CheckOut.DayNumber - request.CheckIn.DayNumber) throw new InputValidationException("Nights must match the booking dates");
            if (item.Nights > 3660) throw new InputValidationException("Stay exceeds the pricing calendar");
            try { Booking.ValidateLineItemPrice(item.RoomId, item.PricePerNight, item.Nights, item.NightlyAmounts); }
            catch (BusinessRuleException e) { throw new InputValidationException(e.Message); }
        }
    }
}
