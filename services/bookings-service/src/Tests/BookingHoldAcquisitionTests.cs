using System;
using System.Threading;
using System.Threading.Tasks;
using Bookings.Common.Exceptions;
using Bookings.Common.ValueObjects;
using BookingService.Application.Abstractions;
using BookingService.Application.Commands;
using BookingService.Application.Events;
using BookingService.Application.Handlers;
using BookingService.Application.Interfaces;
using BookingService.Domain.Aggregates.Booking;
using MediatR;
using Moq;
using NUnit.Framework;

namespace BookingService.Tests;

[TestFixture]
public class BookingHoldAcquisitionTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void FailureAcquiringOrSavingReleasesAllHolds(bool failSaving)
    {
        var bookingId = Guid.NewGuid();
        var inventory = new Mock<IInventoryGateway>();
        var repository = new Mock<IBookingRepository>();
        var uow = new Mock<IUnitOfWork>();
        uow.SetupGet(x => x.Bookings).Returns(repository.Object);
        var publisher = new Mock<IPublisher>();
        if (failSaving)
            uow.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new BusinessRuleException("Persistence failed"));
        else
            inventory.Setup(x => x.ReserveAsync(bookingId, 102, It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new BusinessRuleException("Room just taken"));
        var checkIn = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(1));
        var command = new CreateBookingCommand(bookingId, Guid.NewGuid(), checkIn, checkIn.AddDays(2),
            [new CreateBookingItem(101, 2, 0, 2, new Money(100, "EUR")),
             new CreateBookingItem(102, 2, 0, 2, new Money(100, "EUR"))], null);
        IRequestHandler<CreateBookingCommand> handler = new CreateBookingCommandHandler(inventory.Object, uow.Object, publisher.Object, new HoldPeriod());

        Assert.ThrowsAsync<BusinessRuleException>(() => handler.Handle(command, CancellationToken.None));

        inventory.Verify(x => x.ReleaseAsync(bookingId, 101, CancellationToken.None), Times.Once);
        inventory.Verify(x => x.ReleaseAsync(bookingId, 102, CancellationToken.None), Times.Once);
        publisher.Verify(x => x.Publish(It.IsAny<BookingInitiated>(), It.IsAny<CancellationToken>()),
            failSaving ? Times.Once() : Times.Never());
        if (!failSaving)
            repository.Verify(x => x.AddAsync(It.IsAny<Booking>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
