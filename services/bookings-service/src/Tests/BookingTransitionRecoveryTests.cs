using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Bookings.Common.Events;
using Bookings.Common.Exceptions;
using Bookings.Common.ValueObjects;
using BookingService.Application;
using BookingService.Application.Abstractions;
using BookingService.Application.Commands;
using BookingService.Application.DTOs;
using BookingService.Application.Interfaces;
using BookingService.Domain.Aggregates.Booking;
using BookingService.Infrastructure.Adapters;
using BookingService.Infrastructure.Integration;
using BookingService.Infrastructure.Jobs;
using BookingService.Infrastructure.Messaging.MassTransit;
using BookingService.Infrastructure.Persistence;
using BookingService.Infrastructure.UoW;
using MassTransit;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Npgsql;
using NUnit.Framework;

namespace BookingService.Tests;

[NonParallelizable]
public class BookingTransitionRecoveryTests
{
    private static ServiceProvider BuildHost(IInventoryGateway rooms)
    {
        var connection = Environment.GetEnvironmentVariable("BOOKING_TEST_POSTGRES");
        if (string.IsNullOrEmpty(connection)) Assert.Ignore("Requires an isolated PostgreSQL database.");
        if (new NpgsqlConnectionStringBuilder(connection).Database != "booking_concurrency_test")
            Assert.Fail("Expected isolated booking_concurrency_test database.");

        return new ServiceCollection().AddLogging().AddApplication()
            .AddMediatR(c => c.RegisterServicesFromAssemblyContaining<CreateBookingIntegrationPublisher>())
            .AddTransient<IPipelineBehavior<CreateBookingCommand, Unit>, BookingCreationBehavior>()
            .AddTransient<IPipelineBehavior<SetBookingStatusCommand, Unit>, BookingTransitionBehavior>()
            .AddDbContext<BookingDbContext>(o => o.UseNpgsql(connection).UseSnakeCaseNamingConvention())
            .AddScoped<IBookingRepository, BookingRepository>()
            .AddScoped<IUnitOfWork, EfUnitOfWork>()
            .AddScoped<IDomainEventDispatcher, DomainEventDispatcher>()
            .AddSingleton(rooms)
            .AddSingleton<InventoryRecoveryWorker>()
            .AddMassTransit(x =>
            {
                x.AddEntityFrameworkOutbox<BookingDbContext>(o => { o.UsePostgres(); o.UseBusOutbox(); });
                x.UsingInMemory((_, _) => { });
            }).BuildServiceProvider(true);
    }

    [Test]
    public async Task GuestHistoryCountsBookingsOnceAcrossPagesAndSeparatesCurrencies()
    {
        await using var host = BuildHost(Mock.Of<IInventoryGateway>());
        await using var scope = host.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BookingDbContext>();
        await db.Database.MigrateAsync();
        var owner = Guid.NewGuid();
        var today = new DateOnly(2030, 7, 12);
        var created = DateTime.UtcNow.Date;
        Booking Seed(Guid guest, int days, string currency, bool confirmed = true)
        {
            var booking = Booking.Create(Guid.NewGuid(), guest, today.AddDays(days - 2), today.AddDays(days));
            booking.AddLineItem(101, 1, 0, 2, new Money(45.25m, currency));
            booking.MarkAwaitingPayment();
            if (confirmed)
            {
                booking.MarkReserved();
                booking.MarkConfirmed();
            }
            db.Bookings.Add(booking);
            db.Entry(booking).Property(b => b.CreatedAtUtc).CurrentValue = created;
            return booking;
        }
        var past = Seed(owner, 0, "EUR");
        var quoted = new[] { 10m, 11.33m };
        past.AddLineItem(102, 1, 0, 2, new Money(10m), quoted);
        quoted[1] = 50m;
        var future = Seed(owner, 4, "USD");
        var cancelled = Seed(owner, -1, "EUR");
        cancelled.MarkCancelled("changed plans");
        var pending = Seed(owner, 2, "EUR", false);
        Seed(Guid.NewGuid(), -5, "EUR");
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var repo = scope.ServiceProvider.GetRequiredService<IBookingRepository>();
        var first = await repo.GetHistoryAsync(owner, today, 1, 2, default);
        var next = await repo.GetHistoryAsync(owner, today, 2, 2, default);
        Assert.That(first.Bookings.Concat(next.Bookings).Select(b => b.Id),
            Is.EqualTo(new[] { past.Id, future.Id, cancelled.Id, pending.Id }.OrderByDescending(id => id)));
        Assert.That(first.BookingIds, Is.EquivalentTo(new[] { past.Id, future.Id, cancelled.Id, pending.Id }));
        Assert.That(first.Summary.TotalBookings, Is.EqualTo(4));
        Assert.That(first.Summary.ConfirmedBookings, Is.EqualTo(2));
        Assert.That(first.Summary.PastStays, Is.EqualTo(1));
        Assert.That(first.Summary.ConfirmedTotals.Select(t => (t.Currency, t.Amount)),
            Is.EqualTo(new[] { ("EUR", 111.83m), ("USD", 90.50m) }));
        var restored = first.Bookings.Concat(next.Bookings).Single(b => b.Id == past.Id);
        Assert.That(restored.TotalPrice.Amount, Is.EqualTo(111.83m));
        Assert.That(restored.Items.Single(i => i.RoomId == 102).NightlyAmounts, Is.EqualTo(new[] { 10m, 11.33m }));
        Assert.That(next.Summary.ConfirmedTotals, Is.EqualTo(first.Summary.ConfirmedTotals));
        Assert.That(future.TotalPrice.Currency, Is.EqualTo("USD"));
        var empty = await repo.GetHistoryAsync(Guid.NewGuid(), today, 1, 20, default);
        Assert.That(empty.Summary.TotalBookings, Is.Zero);
        Assert.That(empty.Summary.ConfirmedTotals, Is.Empty);
    }

    [Test]
    public async Task ClosureRequiresSettledStaysAndPreventsLateCreation()
    {
        await using var host = BuildHost(Mock.Of<IInventoryGateway>());
        await using var scope = host.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BookingDbContext>();
        await db.Database.MigrateAsync();
        var today = new DateOnly(2030, 7, 12);
        var owner = Guid.NewGuid();
        var stranger = Guid.NewGuid();
        Booking Seed(Guid guest)
        {
            var booking = Booking.Create(Guid.NewGuid(), guest, today.AddDays(-2), today);
            booking.MarkAwaitingPayment();
            db.Bookings.Add(booking);
            return booking;
        }
        var stay = Seed(owner);
        var cancelled = Seed(owner);
        cancelled.MarkCancelled("changed plans");
        var other = Seed(stranger);
        await db.SaveChangesAsync();
        var spending = new Mock<IGuestSpending>(MockBehavior.Strict);
        var erasure = new GuestErasure(db, spending.Object);
        Task<ClosureResult> Close() => erasure.CloseAsync(owner, today, default);
        Assert.That(await erasure.IsClosedAsync(owner, default), Is.False);
        Assert.That(await Close(), Is.EqualTo(ClosureResult.ActiveBooking));
        stay.MarkReserved();
        stay.MarkConfirmed();
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        Assert.That(await erasure.CloseAsync(owner, today.AddDays(-1), default), Is.EqualTo(ClosureResult.ActiveBooking));
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO pending_inventory_transitions(booking_id,target) VALUES ({stay.Id},'Cancelled')");
        Assert.That(await Close(), Is.EqualTo(ClosureResult.ActiveBooking));
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE FROM pending_inventory_transitions WHERE booking_id={stay.Id}");
        var paid = new ExportPayment(stay.Id, 100, "EUR", "succeeded", DateTime.UtcNow);
        spending.SetupSequence(p => p.GetPaymentsAsync(It.IsAny<Guid[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((System.Collections.Generic.IReadOnlyList<ExportPayment>)null)
            .ReturnsAsync([])
            .ReturnsAsync([paid, paid with { BookingId = cancelled.Id }])
            .ReturnsAsync([paid, paid with { BookingId = cancelled.Id, Status = "refunded" }])
            .ReturnsAsync([]);
        Assert.That(await Close(), Is.EqualTo(ClosureResult.Unavailable));
        Assert.That(await Close(), Is.EqualTo(ClosureResult.UnsettledPayment));
        Assert.That(await Close(), Is.EqualTo(ClosureResult.UnsettledPayment));
        Assert.That(await db.Bookings.CountAsync(b => b.GuestId == owner), Is.EqualTo(2));
        Assert.That(await erasure.IsClosedAsync(owner, default), Is.False);
        Assert.That(await Close(), Is.EqualTo(ClosureResult.Complete));
        Assert.That(await erasure.IsClosedAsync(owner, default), Is.True);
        Assert.That(await erasure.IsClosedAsync(stranger, default), Is.False);
        Assert.That(await Close(), Is.EqualTo(ClosureResult.Complete));
        var owners = await db.Bookings.Where(b => b.Id == stay.Id || b.Id == cancelled.Id)
            .Select(b => b.GuestId).Distinct().ToArrayAsync();
        Assert.That(owners, Has.Length.EqualTo(2));
        Assert.That(owners, Does.Not.Contain(owner));
        Assert.That(await db.Bookings.AnyAsync(b => b.Id == other.Id && b.GuestId == stranger), Is.True);
        var create = new CreateBookingCommand(Guid.NewGuid(), owner, today, today.AddDays(1),
            [new CreateBookingItem(101, 1, 0, 1, new Money(100, "EUR"))], null);
        Assert.ThrowsAsync<BusinessRuleException>(() => new BookingCreationBehavior(db).Handle(create,
            _ => throw new AssertionException("Closed account reached inventory"), default));
    }

    [Test]
    public async Task DuplicateBookingIdCannotReleaseTheWinnersHold()
    {
        var rooms = new Mock<IInventoryGateway>();
        await using var host = BuildHost(rooms.Object);
        await using var first = host.CreateAsyncScope();
        await using var second = host.CreateAsyncScope();
        var db = first.ServiceProvider.GetRequiredService<BookingDbContext>();
        await db.Database.MigrateAsync();
        var day = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(5));
        var create = new CreateBookingCommand(Guid.NewGuid(), Guid.NewGuid(), day, day.AddDays(1),
            [new CreateBookingItem(101, 1, 0, 1, new Money(100, "EUR"))], null);
        var other = second.ServiceProvider.GetRequiredService<ISender>();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var tx = await db.Database.BeginTransactionAsync();
        await first.ServiceProvider.GetRequiredService<ISender>().Send(create, deadline.Token);
        Assert.ThrowsAsync<BusinessRuleException>(() => other.Send(create, deadline.Token));
        await tx.CommitAsync();
        var changed = create with { GuestId = Guid.NewGuid(), CheckIn = day.AddDays(2), CheckOut = day.AddDays(3) };
        Assert.ThrowsAsync<BusinessRuleException>(() => other.Send(changed, deadline.Token));
        var saved = await db.Bookings.AsNoTracking().SingleAsync(x => x.Id == create.BookingId);
        rooms.Verify(r => r.ReserveAsync(create.BookingId, 101, day, day.AddDays(1), saved.PaymentDeadlineUtc, It.IsAny<CancellationToken>()), Times.Once);
        rooms.Verify(r => r.ReleaseAsync(create.BookingId, 101, It.IsAny<CancellationToken>()), Times.Never);
        Assert.That(await Events(db, create.BookingId, "CreateBooking"), Is.EqualTo(1));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task CreationAndSagaTriggerShareTheSameCommit(bool commit)
    {
        await using var host = BuildHost(Mock.Of<IInventoryGateway>());
        await using var scope = host.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BookingDbContext>();
        await db.Database.MigrateAsync();
        var id = Guid.NewGuid();
        var day = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(5));
        await using var tx = await db.Database.BeginTransactionAsync();
        await scope.ServiceProvider.GetRequiredService<ISender>().Send(new CreateBookingCommand(
            id, Guid.NewGuid(), day, day.AddDays(1), [new CreateBookingItem(101, 1, 0, 1, new Money(100, "EUR"))], null));
        Assert.That(await Events(db, id, "CreateBooking"), Is.EqualTo(1));
        if (commit) await tx.CommitAsync();
        else await tx.RollbackAsync();

        await using var observer = host.CreateAsyncScope();
        var read = observer.ServiceProvider.GetRequiredService<BookingDbContext>();
        Assert.That(await read.Bookings.AnyAsync(x => x.Id == id), Is.EqualTo(commit));
        Assert.That(await Events(read, id, "CreateBooking"), Is.EqualTo(commit ? 1 : 0));
        Assert.That(await Events(read, id, "BookingStatusChangedV1"), Is.EqualTo(commit ? 1 : 0));
    }

    private static Task<int> Events(BookingDbContext db, Guid id, string type) =>
        db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM outbox_message
            WHERE body LIKE {"%" + id + "%"} AND message_type LIKE {"%:" + type + "%"}
            """).SingleAsync();

    [Test]
    public async Task ConfirmationAndRepeatedCancellationStageTwoPrivateStatusEvents()
    {
        await using var host = BuildHost(Mock.Of<IInventoryGateway>());
        await using var scope = host.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BookingDbContext>();
        await db.Database.MigrateAsync();
        var day = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(8));
        var owner = Guid.NewGuid();
        var booking = Booking.Create(Guid.NewGuid(), owner, day, day.AddDays(1));
        booking.AddLineItem(101, 1, 0, 1, new Money(100, "EUR"));
        booking.MarkAwaitingPayment();
        booking.MarkReserved();
        db.Add(booking);
        db.SaveChanges();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        await sender.Send(new SetBookingStatusCommand(booking.Id, BookingStatus.Confirmed) { PmsNumber = "PMS-original" });
        var cancel = new SetBookingStatusCommand(booking.Id, BookingStatus.Cancelled, "Private reason");
        await sender.Send(cancel);
        await sender.Send(cancel);
        Assert.That(await Events(db, booking.Id, "BookingStatusChangedV1"), Is.EqualTo(2));
        Assert.That(await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM outbox_message WHERE body LIKE {"%" + booking.Id + "%"}
              AND body LIKE '%PMS-original%' AND body LIKE '%Confirmed%'
            """).SingleAsync(), Is.EqualTo(1));
        Assert.That(await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM outbox_message WHERE body LIKE {"%" + booking.Id + "%"}
              AND body LIKE '%PMS-original%' AND body LIKE '%Cancelled%'
            """).SingleAsync(), Is.Zero);
        Assert.That(await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM outbox_message
            WHERE message_type LIKE '%:BookingStatusChangedV1%' AND body LIKE {"%" + booking.Id + "%"}
              AND body LIKE {"%" + owner + "%"} AND body NOT LIKE '%Private reason%'
            """).SingleAsync(), Is.EqualTo(2));
    }

    [TestCase(BookingStatus.Confirmed, false)]
    [TestCase(BookingStatus.Cancelled, false)]
    [TestCase(BookingStatus.Expired, false)]
    [TestCase(BookingStatus.Failed, false)]
    [TestCase(BookingStatus.Confirmed, true)]
    public async Task LostDatabaseSessionAfterFirstRoomIsRecoveredOnRestart(BookingStatus target, bool loseSecondHold)
    {
        var id = Guid.NewGuid();
        var rooms = new Mock<IInventoryGateway>();
        var reserved = new System.Collections.Generic.HashSet<long> { 101, 102 };
        var permanent = new System.Collections.Generic.HashSet<long>();
        var interrupted = false;
        var guest = Guid.NewGuid();
        var previous = target is BookingStatus.Confirmed or BookingStatus.Cancelled
            ? BookingStatus.Reserved : BookingStatus.AwaitingPayment;
        var command = new SetBookingStatusCommand(id, target, target == BookingStatus.Cancelled ? "Test" : null)
            { PmsNumber = target == BookingStatus.Confirmed ? "PMS-recovered" : null };
        await using (var host = BuildHost(rooms.Object))
        {
            await using var scope = host.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BookingDbContext>();
            await db.Database.MigrateAsync();
            var day = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7));
            var booking = Booking.Create(id, guest, day, day.AddDays(1));
            foreach (var room in reserved) booking.AddLineItem(room, 1, 0, 1, new Money(100, "EUR"));
            booking.MarkAwaitingPayment();
            if (previous == BookingStatus.Reserved) booking.MarkReserved();
            db.Add(booking);
            db.SaveChanges();
            await db.Database.OpenConnectionAsync();
            var session = ((NpgsqlConnection)db.Database.GetDbConnection()).ProcessID;
            await using var observer = host.CreateAsyncScope();
            var read = observer.ServiceProvider.GetRequiredService<BookingDbContext>();
            async Task DisconnectOnce()
            {
                if (interrupted) return;
                interrupted = true;
                // Disconnect only this test's own backend after the remote effect.
                Assert.That(await read.Database.SqlQuery<bool>($"""
                    SELECT pg_terminate_backend({session}) AS "Value"
                    """).SingleAsync(), Is.True);
                throw new System.IO.IOException("Response lost after inventory update");
            }

            rooms.Setup(x => x.ConfirmAsync(id, It.IsAny<long>(), It.IsAny<CancellationToken>()))
                .Returns(async (Guid _, long room, CancellationToken _) =>
                {
                    if (!reserved.Contains(room)) throw new HoldUnavailableException("Hold expired");
                    permanent.Add(room);
                    await DisconnectOnce();
                });
            rooms.Setup(x => x.ReleaseAsync(id, It.IsAny<long>(), It.IsAny<CancellationToken>()))
                .Returns(async (Guid _, long room, CancellationToken _) =>
                {
                    reserved.Remove(room);
                    permanent.Remove(room);
                    await DisconnectOnce();
                });

            var sender = scope.ServiceProvider.GetRequiredService<ISender>();
            Assert.CatchAsync<Exception>(async () => await sender.Send(command));
            Assert.That(interrupted, Is.True);
            Assert.That((await read.Bookings.AsNoTracking().SingleAsync(x => x.Id == id)).Status, Is.EqualTo(previous));
            Assert.That(await Events(read, id, "BookingCancellationRecorded"), Is.Zero);
            Assert.That(await Events(read, id, "BookingStatusChangedV1"), Is.Zero);
            Assert.That(await read.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE pending_inventory_transitions SET retry_at = now() WHERE booking_id = {id}
                """), Is.EqualTo(1));
        }

        if (loseSecondHold) reserved.IntersectWith(permanent);
        await using var restarted = BuildHost(rooms.Object);
        var worker = restarted.GetRequiredService<InventoryRecoveryWorker>();
        await worker.RecoverDueAsync(CancellationToken.None);
        await worker.RecoverDueAsync(CancellationToken.None);
        await using var check = restarted.CreateAsyncScope();
        var verify = check.ServiceProvider.GetRequiredService<BookingDbContext>();
        var expected = loseSecondHold ? BookingStatus.Cancelled : target;
        var persisted = await verify.Bookings.SingleAsync(x => x.Id == id);
        Assert.That(persisted.Status, Is.EqualTo(expected));
        Assert.That(persisted.ConfirmedAtUtc.HasValue, Is.EqualTo(expected == BookingStatus.Confirmed));
        Assert.That(await verify.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM pending_inventory_transitions WHERE booking_id = {id}
            """).SingleAsync(), Is.Zero);
        Assert.That(await Events(verify, id, "BookingCancellationRecorded"), Is.EqualTo(expected == BookingStatus.Cancelled ? 1 : 0));
        Assert.That(permanent.Count, Is.EqualTo(expected == BookingStatus.Confirmed ? 2 : 0));
        Assert.That(reserved.Count, Is.EqualTo(permanent.Count));
        var calls = rooms.Invocations.Count;
        await check.ServiceProvider.GetRequiredService<ISender>().Send(command with { ResumeOnly = true });
        Assert.That(rooms.Invocations.Count, Is.EqualTo(calls));
        Assert.That(await Events(verify, id, "BookingStatusChangedV1"), Is.EqualTo(1));
        Assert.That(await verify.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM outbox_message WHERE body LIKE {"%" + id + "%"}
              AND body LIKE '%PMS-recovered%'
            """).SingleAsync(), Is.EqualTo(expected == BookingStatus.Confirmed ? 1 : 0));
    }
}
