using Bookings.Common;
using Bookings.Common.ValueObjects;

using System;
using System.Linq;

namespace BookingService.Domain.Aggregates.Booking;

public sealed class BookingLineItem : Entity
{
    public BookingLineItem(Guid bookingId, long roomId, int adults, int children, int nights, Money pricePerNight, decimal[]? nightlyAmounts = null)
    {
        Id = Guid.NewGuid();
        BookingId = bookingId;
        RoomId = roomId;
        Adults = adults;
        Children = children;
        Nights = nights;
        PricePerNight = pricePerNight;
        NightlyAmounts = nightlyAmounts?.ToArray();
        QuotedTotal = NightlyAmounts?.Sum();
    }

    private BookingLineItem() { PricePerNight = null!; }  // Materialized by EF Core.

    public Guid Id { get; private set; }
    public Guid BookingId { get; set; }
    public long RoomId { get; private set; }
    public int Adults { get; private set; }
    public int Children { get; private set; }
    public int Nights { get; private set; }
    public Money PricePerNight { get; private set; }
    // Rows created before the calendar have a single price for the entire stay.
    public decimal[]? NightlyAmounts { get; private set; }
    public decimal? QuotedTotal { get; private set; }
    public decimal SubtotalAmount => QuotedTotal ?? PricePerNight.Amount * Nights;
}
