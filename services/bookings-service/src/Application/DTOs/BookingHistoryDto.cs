using System;
using System.Collections.Generic;
using BookingService.Domain.Aggregates.Booking;

namespace BookingService.Application.DTOs;

public record CurrencyTotal(string Currency, decimal Amount);
public record BookingSummary(int TotalBookings, int ConfirmedBookings, int PastStays,
    IReadOnlyList<CurrencyTotal> ConfirmedTotals, IReadOnlyList<CurrencyTotal>? TotalSpent = null);
public record GuestHistory(IReadOnlyList<Booking> Bookings, BookingSummary Summary, Guid[] BookingIds);
public record BookingHistoryDto(IReadOnlyList<BookingDto> Bookings, BookingSummary Summary, int Page, int PageSize);
