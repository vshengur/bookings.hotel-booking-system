using System;
using System.Globalization;

namespace BookingService.Domain.Aggregates.Booking;

public sealed record HoldPeriod
{
    public const int DefaultMinutes = 15;
    public int Minutes { get; }

    public HoldPeriod(int minutes = DefaultMinutes)
    {
        if (minutes is < 1 or > 1440)
            throw new ArgumentOutOfRangeException(nameof(minutes), "Booking hold must be between 1 and 1440 minutes.");
        Minutes = minutes;
    }

    public static HoldPeriod Parse(string? value) => value == null ? new HoldPeriod()
        : int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var minutes)
            ? new HoldPeriod(minutes)
            : throw new FormatException("Booking:HoldMinutes must be an integer between 1 and 1440.");
}
