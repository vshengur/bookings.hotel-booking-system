using System;
using Bookings.Common.Exceptions;
using Bookings.Common.ValueObjects;
using BookingService.Application.Commands;
using BookingService.Application.Validation;
using BookingService.Domain.Aggregates.Booking;
using NUnit.Framework;

namespace BookingService.Tests;

public class BookingValidationTests
{
    [Test]
    public void CheckInUsesInjectedUtcClock()
    {
        var id = Guid.NewGuid();
        var date = new DateOnly(2030, 1, 2);
        var command = new CreateBookingCommand(id, Guid.NewGuid(), date, date.AddDays(1),
            [new CreateBookingItem(1, 1, 0, 1, new Money(10, "EUR"))], null);
        var clock = new FixedClock(new DateTimeOffset(2030, 1, 2, 0, 0, 0, TimeSpan.Zero));
        Assert.DoesNotThrow(() => new CreateBookingValidator(clock).Validate(command));
        Assert.Throws<InputValidationException>(() => new CreateBookingValidator(new FixedClock(clock.GetUtcNow().AddDays(1))).Validate(command));
    }

    [Test]
    public void DomainRejectsTransitionsOutOfTerminalState()
    {
        var booking = Booking.Create(Guid.NewGuid(), Guid.NewGuid(), new DateOnly(2030, 1, 1), new DateOnly(2030, 1, 2));
        booking.MarkAwaitingPayment();
        booking.MarkExpired();
        Assert.Throws<BusinessRuleException>(() => booking.MarkFailed());
        Assert.Throws<BusinessRuleException>(() => booking.MarkCancelled("late"));
        Assert.That(booking.Status, Is.EqualTo(BookingStatus.Expired));
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [TestCase(0, "EUR")]
    [TestCase(-1, "EUR")]
    [TestCase(10, " ")]
    public void DomainRejectsInvalidPriceWhenAddingRoom(decimal amount, string currency)
    {
        var booking = Booking.Create(Guid.NewGuid(), Guid.NewGuid(), new DateOnly(2030, 1, 1), new DateOnly(2030, 1, 2));
        Assert.Throws<BusinessRuleException>(() => booking.AddLineItem(1, 1, 0, 1, new Money(amount, currency)));
        Assert.That(booking.Items, Is.Empty);
    }

    [Test]
    public void RepeatedTransitionsDoNotChangeStatus()
    {
        var booking = Booking.Create(Guid.NewGuid(), Guid.NewGuid(), new DateOnly(2030, 1, 1), new DateOnly(2030, 1, 2));
        booking.MarkAwaitingPayment();
        booking.MarkReserved();
        Assert.That(booking.ConfirmedAtUtc, Is.Null);
        booking.MarkConfirmed();
        var confirmed = booking.ConfirmedAtUtc;
        Assert.That(confirmed, Is.Not.Null);
        Assert.That(confirmed!.Value.Kind, Is.EqualTo(DateTimeKind.Utc));
        Assert.That(confirmed.Value, Is.InRange(booking.CreatedAtUtc, DateTime.UtcNow));
        Assert.DoesNotThrow(() => booking.MarkConfirmed());
        Assert.That(booking.ConfirmedAtUtc, Is.EqualTo(confirmed));
        Assert.That(booking.Status, Is.EqualTo(BookingStatus.Confirmed));
        Assert.Throws<BusinessRuleException>(() => booking.ValidateTransition(BookingStatus.Pending));
    }

    [Test]
    public void ExpirationRequiresAwaitingPayment()
    {
        var booking = Booking.Create(Guid.NewGuid(), Guid.NewGuid(), new DateOnly(2030, 1, 1), new DateOnly(2030, 1, 2));
        Assert.Throws<BusinessRuleException>(() => booking.MarkExpired());
        booking.MarkAwaitingPayment();
        booking.MarkReserved();
        Assert.Throws<BusinessRuleException>(() => booking.MarkExpired());
        Assert.That(booking.Status, Is.EqualTo(BookingStatus.Reserved));
    }
}
