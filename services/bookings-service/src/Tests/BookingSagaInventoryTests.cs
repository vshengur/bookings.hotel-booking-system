using BookingService.Infrastructure.UoW;
using System;
using System.Threading;
using System.Threading.Tasks;
using Bookings.Common.ValueObjects;
using Bookings.Contracts;
using BookingService.Application.Abstractions;
using BookingService.Application.Commands;
using BookingService.Application.Handlers;
using BookingService.Application.Interfaces;
using BookingService.Domain.Aggregates.Booking;
using BookingService.Infrastructure.Messaging.MassTransit;
using MassTransit;
using MassTransit.Testing;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using NUnit.Framework;

namespace BookingService.Tests;

[TestFixture]
public class BookingSagaInventoryTests
{
    [TestCase("stale-failed")]
    [TestCase("stale-timeout")]
    [TestCase("api-cancel")]
    [TestCase("cancel-before-authorized")]
    [TestCase("cancel-before-declined")]
    [TestCase("cancel-before-pms")]
    [TestCase("cancel-after-confirmation")]
    [TestCase("cancel-before-creation")]
    [TestCase("failed")]
    [TestCase("payment-error")]
    [TestCase("timeout")]
    [TestCase("cancel-awaiting")]
    [TestCase("cancel-reserved")]
    [TestCase("cancel-confirmed")]
    [TestCase("confirm")]
    [TestCase("early-authorized")]
    [TestCase("early-declined")]
    public async Task SagaAppliesInventoryLifecycle(string scenario)
    {
        var booking = Booking.Create(Guid.NewGuid(), Guid.NewGuid(), new DateOnly(2030, 1, 1), new DateOnly(2030, 1, 3));
        booking.AddLineItem(101, 2, 0, 2, new Money(100, "EUR"));
        var repo = new Mock<IBookingRepository>();
        repo.Setup(x => x.GetAsync(booking.Id, It.IsAny<CancellationToken>())).ReturnsAsync(booking);
        var uow = new Mock<IUnitOfWork>();
        uow.SetupGet(x => x.Bookings).Returns(repo.Object);
        var inventory = new Mock<IInventoryGateway>();
        var statusHandler = new SetBookingStatusCommandHandler(uow.Object, inventory.Object);
        var mediator = new Mock<IMediator>();
        mediator.Setup(x => x.Send(It.IsAny<SetBookingStatusCommand>(), It.IsAny<CancellationToken>()))
            .Returns((SetBookingStatusCommand cmd, CancellationToken ct) => statusHandler.Handle(cmd, ct));
        if (scenario == "payment-error")
            mediator.Setup(x => x.Send(It.IsAny<CreatePaymentCommand>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new System.Net.Http.HttpRequestException("Payment provider unavailable"));

        await using var provider = new ServiceCollection()
            .AddSingleton(repo.Object)
            .AddSingleton(mediator.Object)
            .AddMassTransitTestHarness(x =>
            {
                x.AddDelayedMessageScheduler();
                x.AddSagaStateMachine<BookingStateMachine, BookingState>().InMemoryRepository();
                x.UsingInMemory((context, cfg) =>
                {
                    cfg.UseDelayedMessageScheduler();
                    cfg.ConfigureEndpoints(context);
                });
            }).BuildServiceProvider(true);
        var harness = provider.GetRequiredService<ITestHarness>();
        harness.TestTimeout = TimeSpan.FromSeconds(10);
        await harness.Start();
        try
        {
            var saga = harness.GetSagaStateMachineHarness<BookingStateMachine, BookingState>();
            if (scenario == "early-authorized")
            {
                await harness.Bus.Publish(new PaymentAuthorized(booking.Id, "early-payment"));
                Assert.That(await harness.Consumed.Any<PaymentAuthorized>(), Is.True);
            }
            if (scenario == "early-declined")
            {
                await harness.Bus.Publish(new PaymentFailed(booking.Id, "early-decline"));
                Assert.That(await harness.Consumed.Any<PaymentFailed>(), Is.True);
            }
            if (scenario.StartsWith("early-"))
            {
                Assert.That(booking.Status, Is.EqualTo(BookingStatus.Created));
                mediator.VerifyNoOtherCalls();
            }
            if (scenario == "cancel-before-creation") booking.MarkCancelled("API");
            await harness.Bus.Publish(new CreateBooking(booking.Id));
            if (scenario == "cancel-before-creation")
            {
                Assert.That(await saga.Exists(booking.Id, x => x.Cancelled), Is.Not.Null);
                mediator.Verify(x => x.Send(It.IsAny<CreatePaymentCommand>(), It.IsAny<CancellationToken>()), Times.Never);
                return;
            }
            if (scenario == "early-authorized")
            {
                Assert.That(await saga.Exists(booking.Id, x => x.Reserved), Is.Not.Null);
                await harness.Bus.Publish(new PmsConfirmed(booking.Id, "PMS-early"));
                Assert.That(await saga.Exists(booking.Id, x => x.Confirmed), Is.Not.Null);
                Assert.That(booking.Status, Is.EqualTo(BookingStatus.Confirmed));
                mediator.Verify(x => x.Send(It.IsAny<RequestPmsConfirmationCommand>(), It.IsAny<CancellationToken>()), Times.Once);
                inventory.Verify(x => x.ConfirmAsync(booking.Id, 101, It.IsAny<CancellationToken>()), Times.Once);
                return;
            }
            if (scenario == "early-declined")
            {
                Assert.That(await saga.Exists(booking.Id, x => x.Failed), Is.Not.Null);
                Assert.That(booking.Status, Is.EqualTo(BookingStatus.Failed));
                inventory.Verify(x => x.ReleaseAsync(booking.Id, 101, It.IsAny<CancellationToken>()), Times.Once);
                return;
            }
            if (scenario == "payment-error")
            {
                Assert.That(await saga.Exists(booking.Id, x => x.Failed), Is.Not.Null);
                Assert.That(booking.Status, Is.EqualTo(BookingStatus.Failed));
                inventory.Verify(x => x.ReleaseAsync(booking.Id, 101, It.IsAny<CancellationToken>()), Times.Once);
                return;
            }
            Assert.That(await saga.Exists(booking.Id, x => x.AwaitingPayment), Is.Not.Null);
            if (scenario is "confirm" or "cancel-reserved" or "cancel-confirmed" or "cancel-before-pms" or "cancel-after-confirmation")
            {
                await harness.Bus.Publish(new PaymentAuthorized(booking.Id, "payment"));
                Assert.That(await saga.Exists(booking.Id, x => x.Reserved), Is.Not.Null);
                await harness.Bus.Publish(new PaymentAuthorized(booking.Id, "payment"));
                Assert.That(await saga.Consumed.Any<PaymentAuthorized>(), Is.True);
                if (scenario is "confirm" or "cancel-confirmed" or "cancel-after-confirmation")
                {
                    await harness.Bus.Publish(new PmsConfirmed(booking.Id, "PMS-1"));
                    Assert.That(await saga.Exists(booking.Id, x => x.Confirmed), Is.Not.Null);
                    mediator.Verify(x => x.Send(It.Is<SetBookingStatusCommand>(c =>
                        c.Status == BookingStatus.Confirmed && c.PmsNumber == "PMS-1"),
                        It.IsAny<CancellationToken>()), Times.Once);
                }
            }
            if (scenario is "stale-timeout" or "stale-failed")
            {
                var failed = scenario == "stale-failed";
                if (failed) booking.MarkFailed();
                else booking.MarkCancelled("Earlier cancellation");
                await harness.Bus.Publish(new BookingStateMachine.PaymentTimeoutExpired(booking.Id));
                Assert.That(await saga.Exists(booking.Id, x => failed ? x.Failed : x.Cancelled), Is.Not.Null);
                Assert.That(booking.Status, Is.EqualTo(failed ? BookingStatus.Failed : BookingStatus.Cancelled));
                inventory.Verify(x => x.ReleaseAsync(booking.Id, 101, It.IsAny<CancellationToken>()), Times.Never);
                return;
            }
            if (scenario is "api-cancel" or "cancel-before-authorized" or "cancel-before-declined" or
                "cancel-before-pms" or "cancel-after-confirmation")
            {
                await statusHandler.Handle(new SetBookingStatusCommand(booking.Id, BookingStatus.Cancelled, "API"), CancellationToken.None);
                if (scenario == "cancel-before-authorized")
                {
                    await harness.Bus.Publish(new PaymentAuthorized(booking.Id, "late"));
                    Assert.That(await saga.Consumed.Any<PaymentAuthorized>(), Is.True);
                    mediator.Verify(x => x.Send(It.IsAny<RequestPmsConfirmationCommand>(), It.IsAny<CancellationToken>()), Times.Never);
                }
                if (scenario == "cancel-before-declined")
                {
                    await harness.Bus.Publish(new PaymentFailed(booking.Id, "late"));
                    Assert.That(await saga.Consumed.Any<PaymentFailed>(), Is.True);
                }
                if (scenario == "cancel-before-pms")
                {
                    await harness.Bus.Publish(new PmsConfirmed(booking.Id, "late"));
                    Assert.That(await saga.Consumed.Any<PmsConfirmed>(), Is.True);
                    inventory.Verify(x => x.ConfirmAsync(booking.Id, 101, It.IsAny<CancellationToken>()), Times.Never);
                }
                await harness.Bus.Publish(new BookingCancellationRecorded(booking.Id));
                Assert.That(await saga.Exists(booking.Id, x => x.Cancelled), Is.Not.Null);
                mediator.Verify(x => x.Send(It.Is<RefundPaymentCommand>(c => c.BookingId == booking.Id),
                    It.IsAny<CancellationToken>()), Times.Once);
                await harness.Bus.Publish(new BookingStateMachine.PaymentTimeoutExpired(booking.Id));
                Assert.That(await saga.Consumed.Any<BookingStateMachine.PaymentTimeoutExpired>(), Is.True);
                Assert.That(booking.Status, Is.EqualTo(BookingStatus.Cancelled));
                Assert.That(harness.Published.Select<Fault<PaymentAuthorized>>(), Is.Empty);
                Assert.That(harness.Published.Select<Fault<PaymentFailed>>(), Is.Empty);
                Assert.That(harness.Published.Select<Fault<PmsConfirmed>>(), Is.Empty);
            }
            else if (scenario == "failed")
            {
                await harness.Bus.Publish(new PaymentFailed(booking.Id, "Declined"));
                Assert.That(await saga.Exists(booking.Id, x => x.Failed), Is.Not.Null);
                Assert.That(booking.Status, Is.EqualTo(BookingStatus.Failed));
            }
            else if (scenario == "timeout")
            {
                await harness.Bus.Publish(new BookingStateMachine.PaymentTimeoutExpired(booking.Id));
                Assert.That(await saga.Exists(booking.Id, x => x.Cancelled), Is.Not.Null);
                Assert.That(booking.Status, Is.EqualTo(BookingStatus.Expired));
            }
            else if (scenario.StartsWith("cancel"))
            {
                await harness.Bus.Publish(new CancelBooking(booking.Id, "User cancelled"));
                Assert.That(await saga.Exists(booking.Id, x => x.Cancelled), Is.Not.Null);
                Assert.That(booking.Status, Is.EqualTo(BookingStatus.Cancelled));
            }
            if (scenario == "confirm")
            {
                await harness.Bus.Publish(new CreateBooking(booking.Id));
                await harness.Bus.Publish(new PmsConfirmed(booking.Id, "PMS-replay"));
                Assert.That(await saga.Consumed.Any<PmsConfirmed>(x => x.Context.Message.PmsNumber == "PMS-replay"), Is.True);
                Assert.That(harness.Published.Select<Fault<PmsConfirmed>>(), Is.Empty);
                Assert.That(harness.Published.Select<Fault<CreateBooking>>(), Is.Empty);
                mediator.Verify(x => x.Send(It.IsAny<CreatePaymentCommand>(), It.IsAny<CancellationToken>()), Times.Once);
                inventory.Verify(x => x.ConfirmAsync(booking.Id, 101, It.IsAny<CancellationToken>()), Times.Once);
            }
            else
                inventory.Verify(x => x.ReleaseAsync(booking.Id, 101, It.IsAny<CancellationToken>()), Times.Once);
        }
        finally
        {
            await harness.Stop();
        }
    }
}
