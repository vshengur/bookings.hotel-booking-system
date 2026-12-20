using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Bookings.Common.Events;
using Bookings.Common.ValueObjects;
using Bookings.Contracts;
using BookingService.Application;
using BookingService.Application.Abstractions;
using BookingService.Application.Commands;
using BookingService.Application.Interfaces;
using BookingService.Domain.Aggregates.Booking;
using BookingService.Infrastructure.Messaging.MassTransit;
using BookingService.Infrastructure.Persistence;
using BookingService.Infrastructure.UoW;
using MassTransit;
using MassTransit.Testing;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Npgsql;
using NUnit.Framework;

namespace BookingService.Tests;

[NonParallelizable]
public class LiveTimeoutTests
{
    [Test]
    public async Task TimeoutMessageExpiresBookingAndReleasesRoom()
    {
        var connection = Environment.GetEnvironmentVariable("BOOKING_TEST_POSTGRES");
        var port = Environment.GetEnvironmentVariable("BOOKING_TEST_RABBIT_PORT");
        var password = Environment.GetEnvironmentVariable("BOOKING_TEST_RABBIT_PASSWORD");
        if (string.IsNullOrEmpty(connection) || string.IsNullOrEmpty(port) || string.IsNullOrEmpty(password))
            Assert.Ignore("Requires disposable PostgreSQL and RabbitMQ. See deploy/scripts/test-bookings.ps1.");
        if (new NpgsqlConnectionStringBuilder(connection).Database != "booking_concurrency_test")
            Assert.Fail("Expected isolated booking_concurrency_test database.");

        var id = Guid.NewGuid();
        var guest = Guid.NewGuid();
        var inventory = new Mock<IInventoryGateway>();
        var payment = new Mock<IPaymentGateway>();
        await using var host = new ServiceCollection().AddLogging().AddApplication()
            .AddTransient<IPipelineBehavior<SetBookingStatusCommand, Unit>, BookingTransitionBehavior>()
            .AddDbContext<BookingDbContext>(o => o.UseNpgsql(connection).UseSnakeCaseNamingConvention())
            .AddScoped<IBookingRepository, BookingRepository>()
            .AddScoped<IUnitOfWork, EfUnitOfWork>()
            .AddScoped<IDomainEventDispatcher, DomainEventDispatcher>()
            .AddSingleton(inventory.Object)
            .AddSingleton(payment.Object)
            .AddMassTransitTestHarness(x =>
            {
                x.AddEntityFrameworkOutbox<BookingDbContext>(o => { o.UsePostgres(); o.UseBusOutbox(); });
                x.AddSagaStateMachine<BookingStateMachine, BookingState>().InMemoryRepository();
                x.UsingRabbitMq((context, bus) =>
                {
                    bus.Host("127.0.0.1", ushort.Parse(port), "/", h =>
                    {
                        h.Username("booking_test");
                        h.Password(password);
                    });
                    // Deliver the timeout ourselves. The UI run covers actual Hangfire scheduling.
                    bus.UseMessageScheduler(new Uri("queue:booking-test-scheduler"));
                    bus.ReceiveEndpoint(BookingStatusChangedV1.Queue, endpoint =>
                    {
                        endpoint.ConfigureConsumeTopology = false;
                        endpoint.Handler<BookingStatusChangedV1>(_ => Task.CompletedTask);
                    });
                    bus.ConfigureEndpoints(context);
                });
            }).BuildServiceProvider(true);

        await using var scope = host.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BookingDbContext>();
        await db.Database.MigrateAsync();
        var day = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(150));
        var booking = Booking.Create(id, guest, day, day.AddDays(2));
        booking.AddLineItem(101, 2, 0, 2, new Money(100, "EUR"));
        db.Bookings.Add(booking);
        db.SaveChanges();

        var harness = host.GetRequiredService<ITestHarness>();
        harness.TestTimeout = TimeSpan.FromSeconds(15);
        await harness.Start();
        try
        {
            var saga = harness.GetSagaStateMachineHarness<BookingStateMachine, BookingState>();
            await harness.Bus.Publish(new CreateBooking(id));
            Assert.That(await saga.Exists(id, x => x.AwaitingPayment), Is.Not.Null);
            await harness.Bus.Publish(new BookingStateMachine.PaymentTimeoutExpired(id));
            Assert.That(await saga.Exists(id, x => x.Cancelled), Is.Not.Null);
            await db.Entry(booking).ReloadAsync();
            Assert.That(booking.Status, Is.EqualTo(BookingStatus.Expired));
            inventory.Verify(x => x.ReleaseAsync(id, 101, It.IsAny<CancellationToken>()), Times.Once);
            payment.Verify(x => x.RefundAsync(id, It.IsAny<CancellationToken>()), Times.Once);
            Assert.That(await harness.Consumed.Any<BookingStatusChangedV1>(x =>
                x.Context.Message.BookingId == id && x.Context.Message.GuestId == guest &&
                x.Context.Message.Status == "Expired"), Is.True);
        }
        finally { await harness.Stop(); }
    }
}
