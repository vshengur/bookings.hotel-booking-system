using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Bookings.Common.Exceptions;
using Bookings.Common.ValueObjects;
using BookingService.Application.Abstractions;
using BookingService.Application.DTOs;
using BookingService.Application.Interfaces;
using BookingService.Domain.Aggregates.Booking;
using BookingService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Moq;
using Npgsql;
using NUnit.Framework;

namespace BookingService.Tests;

public class StayRegisterTests
{
    private static readonly DateOnly Arrival = new(2031, 4, 20);
    private static readonly DateTime Start = Arrival.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
    private static readonly Guid Staff = Guid.NewGuid();

    private static Booking Confirmed(params long[] rooms)
    {
        var booking = Booking.Create(Guid.NewGuid(), Guid.NewGuid(), Arrival, Arrival.AddDays(2));
        foreach (var id in rooms) booking.AddLineItem(id, 1, 0, 2, new Money(50, "EUR"));
        booking.MarkAwaitingPayment();
        booking.MarkReserved();
        booking.MarkConfirmed();
        return booking;
    }

    [Test]
    public void ArrivalAndDepartureFollowStayDatesAndPreventCancellation()
    {
        var booking = Confirmed(1);
        Assert.Throws<BusinessRuleException>(() => booking.RegisterStay(true, Staff, Start.AddDays(-1)));
        Assert.Throws<BusinessRuleException>(() => booking.RegisterStay(true, Staff, Start.AddDays(2)));
        Assert.Throws<BusinessRuleException>(() => booking.RegisterStay(false, Staff, Start.AddDays(2)));
        booking.RegisterStay(true, Staff, Start);
        Assert.Throws<BusinessRuleException>(() => booking.MarkCancelled("cancel"));
        Assert.Throws<BusinessRuleException>(() => booking.RegisterStay(true, Staff, Start));
        Assert.Throws<BusinessRuleException>(() => booking.RegisterStay(false, Staff, Start.AddDays(1)));
        booking.RegisterStay(false, Staff, Start.AddDays(2));
        Assert.Throws<BusinessRuleException>(() => booking.RegisterStay(false, Staff, Start.AddDays(3)));
        Assert.Throws<BusinessRuleException>(() => booking.MarkCancelled("cancel"));
        Assert.That(booking.Status, Is.EqualTo(BookingStatus.Confirmed));
        var cancelled = Confirmed(1);
        cancelled.MarkCancelled("cancel");
        Assert.Throws<BusinessRuleException>(() => cancelled.RegisterStay(true, Staff, Start));
    }

    [Test]
    public void OnlySettledPaymentsContributeToTotals()
    {
        var summary = StayRegister.Summarize([
            new(Guid.NewGuid(), 12002, "EUR", "succeeded", Start),
            new(Guid.NewGuid(), 7891, "eur", "refunded", Start),
            new(Guid.NewGuid(), 10000, "EUR", "failed", Start),
            new(Guid.NewGuid(), 7000, "USD", "created", Start),
            new(Guid.NewGuid(), 215, "USD", "refunded", Start)]);
        Assert.That(summary, Is.EqualTo(new[] {
            new Receipts("EUR", 198.93m, 78.91m, 120.02m), new Receipts("USD", 2.15m, 2.15m, 0m) }));
    }

    private sealed class Clock : TimeProvider
    {
        internal DateTime Now = Start;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Test]
    public async Task ScopedStaysExcludeMixedBookingsAndSerializeWithCancellation()
    {
        var connection = Environment.GetEnvironmentVariable("BOOKING_TEST_POSTGRES");
        if (string.IsNullOrEmpty(connection)) Assert.Ignore("Requires an isolated booking test database.");
        Assert.That(new NpgsqlConnectionStringBuilder(connection).Database, Is.EqualTo("booking_concurrency_test"));
        var options = new DbContextOptionsBuilder<BookingDbContext>().UseNpgsql(connection).UseSnakeCaseNamingConvention().Options;
        await using var db = new BookingDbContext(options);
        await db.Database.MigrateAsync();
        var stay = Confirmed(88441, 88442);
        var mixed = Confirmed(88441, 88443);
        db.AddRange(stay, mixed);
        db.SaveChanges();
        db.ChangeTracker.Clear();
        var clock = new Clock();
        var spending = new Mock<IGuestSpending>(MockBehavior.Strict);
        spending.Setup(s => s.GetPaymentsAsync(It.Is<Guid[]>(ids => ids.Length == 1 && ids[0] == stay.Id), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { new ExportPayment(stay.Id, 20000, "EUR", "succeeded", Start) });
        var register = new StayRegister(db, clock, spending.Object);
        var page = await register.ReadAsync(new() { [88441] = "A", [88442] = "B" }, Arrival, Arrival.AddDays(1), 1, default);
        Assert.That(page.Stays.Single().Id, Is.EqualTo(stay.Id));
        Assert.That(page.Payments.Single().Net, Is.EqualTo(200m));
        long[] rooms = [88441, 88442];
        Assert.ThrowsAsync<BookingNotFoundException>(() => register.RegisterAsync(rooms, mixed.Id, true, Staff, default));
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO pending_inventory_transitions (booking_id, target) VALUES ({stay.Id}, 'Cancelled')");
        Assert.ThrowsAsync<BusinessRuleException>(() => register.RegisterAsync(rooms, stay.Id, true, Staff, default));
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM pending_inventory_transitions WHERE booking_id={stay.Id}");
        async Task<bool> Arrive()
        {
            await using var session = new BookingDbContext(options);
            try {
                await new StayRegister(session, clock, spending.Object).RegisterAsync(rooms, stay.Id, true, Staff, default);
                return true;
            } catch (BusinessRuleException) { return false; }
        }
        var attempts = await Task.WhenAll(Arrive(), Arrive());
        Assert.That(attempts.Count(x => x), Is.EqualTo(1));
        db.ChangeTracker.Clear();
        clock.Now = Start.AddDays(2);
        await register.RegisterAsync(rooms, stay.Id, false, Staff, default);
        var result = await db.Bookings.AsNoTracking().SingleAsync(b => b.Id == stay.Id);
        Assert.That(result.CheckedInBy, Is.EqualTo(Staff));
        Assert.That(result.CheckedOutAtUtc, Is.EqualTo(clock.Now));
    }
}
