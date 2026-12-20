using System;
using System.Threading;
using System.Threading.Tasks;
using Bookings.Common.ValueObjects;
using BookingService.Application.Commands;
using BookingService.Domain.Aggregates.Booking;
using BookingService.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NUnit.Framework;

namespace BookingService.Tests;

public class BookingTransitionConcurrencyTests
{
    [TestCase(true)]
    [TestCase(false)]
    public async Task WritersSerializeAndRefreshTrackedBookingBeforeInventory(bool cancelFirst)
    {
        var connection = Environment.GetEnvironmentVariable("BOOKING_TEST_POSTGRES");
        if (string.IsNullOrEmpty(connection)) Assert.Ignore("Requires an isolated booking test database.");
        var config = new NpgsqlConnectionStringBuilder(connection);
        if (config.Database != "booking_concurrency_test") Assert.Fail("Expected isolated booking_concurrency_test database.");
        var options = new DbContextOptionsBuilder<BookingDbContext>().UseNpgsql(connection)
            .UseSnakeCaseNamingConvention().Options;
        await using var first = new BookingDbContext(options);
        await using var second = new BookingDbContext(options);
        await first.Database.MigrateAsync();
        var booking = Booking.Create(Guid.NewGuid(), Guid.NewGuid(), new DateOnly(2030, 1, 1), new DateOnly(2030, 1, 3));
        booking.AddLineItem(101, 2, 0, 2, new Money(100, "EUR"));
        booking.MarkAwaitingPayment();
        booking.MarkReserved();
        first.Add(booking);
        first.SaveChanges();
        await second.Database.OpenConnectionAsync();
        var stale = await second.Bookings.SingleAsync(x => x.Id == booking.Id);
        var pid = ((NpgsqlConnection)second.Database.GetDbConnection()).ProcessID;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = deadline.Token;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var proceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var confirm = new SetBookingStatusCommand(booking.Id, BookingStatus.Confirmed);
        var cancel = new SetBookingStatusCommand(booking.Id, BookingStatus.Cancelled, "Test");
        var winner = new BookingTransitionBehavior(first).Handle(cancelFirst ? cancel : confirm, async token =>
        {
            entered.SetResult();
            await proceed.Task.WaitAsync(token);
            if (cancelFirst) booking.MarkCancelled("Test");
            else booking.MarkConfirmed();
            first.SaveChanges();
            return Unit.Value;
        }, ct);
        await entered.Task.WaitAsync(ct);
        var follower = new BookingTransitionBehavior(second).Handle(cancelFirst ? confirm : cancel, _ =>
        {
            Assert.That(cancelFirst, Is.False, "Cancelled bookings must not call inventory");
            Assert.That(stale.Status, Is.EqualTo(BookingStatus.Confirmed));
            stale.MarkCancelled("Test");
            second.SaveChanges();
            return Task.FromResult(Unit.Value);
        }, ct);
        try
        {
            // Observe an actual lock wait, independent of machine speed.
            await using var admin = new NpgsqlConnection(connection);
            await admin.OpenAsync(ct);
            await using var blocked = new NpgsqlCommand("SELECT cardinality(pg_blocking_pids($1)) > 0", admin);
            blocked.Parameters.Add(new NpgsqlParameter<int> { TypedValue = pid });
            while (!Equals(await blocked.ExecuteScalarAsync(ct), true))
            {
                Assert.That(follower.IsCompleted, Is.False, "Second writer passed the row lock");
                await Task.Delay(20, ct);
            }
        }
        finally
        {
            proceed.TrySetResult();
            await winner;
            if (cancelFirst) Assert.ThrowsAsync<BookingAlreadyCancelledException>(async () => await follower);
            else await follower;
        }
        await first.Entry(booking).ReloadAsync(ct);
        Assert.That(booking.Status, Is.EqualTo(BookingStatus.Cancelled));
    }
}
