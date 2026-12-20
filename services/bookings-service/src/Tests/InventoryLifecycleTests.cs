using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Bookings.Common.Exceptions;
using Bookings.Common.ValueObjects;
using BookingService.Application.Abstractions;
using BookingService.Application.Commands;
using BookingService.Application.Handlers;
using BookingService.Application.Interfaces;
using BookingService.Domain.Aggregates.Booking;
using Moq;
using NUnit.Framework;

namespace BookingService.Tests;

[TestFixture]
public class InventoryLifecycleTests
{
    private Booking _booking = null!;
    private Mock<IInventoryGateway> _inventory = null!;
    private Mock<IUnitOfWork> _uow = null!;
    private SetBookingStatusCommandHandler _handler = null!;

    [SetUp]
    public void SetUp()
    {
        _booking = Booking.Create(Guid.NewGuid(), Guid.NewGuid(), new DateOnly(2030, 1, 1), new DateOnly(2030, 1, 3));
        _booking.AddLineItem(101, 2, 0, 2, new Money(100, "EUR"));
        _booking.MarkAwaitingPayment();
        var repo = new Mock<IBookingRepository>();
        repo.Setup(x => x.GetAsync(_booking.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_booking);
        _uow = new Mock<IUnitOfWork>();
        _uow.SetupGet(x => x.Bookings).Returns(repo.Object);
        _inventory = new Mock<IInventoryGateway>();
        _handler = new SetBookingStatusCommandHandler(_uow.Object, _inventory.Object);
    }

    [Test]
    public async Task ConfirmationMustMakeHoldPermanentBeforeSaving()
    {
        _booking.MarkReserved();
        _inventory.Setup(x => x.ConfirmAsync(_booking.Id, 101, It.IsAny<CancellationToken>()))
            .Callback(() => Assert.That(_booking.Status, Is.EqualTo(BookingStatus.Reserved)))
            .Returns(Task.CompletedTask);
        await SetStatus(BookingStatus.Confirmed);
        _inventory.Setup(x => x.ConfirmAsync(_booking.Id, 101, It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        await SetStatus(BookingStatus.Confirmed); // retry after a lost response
        Assert.That(_booking.Status, Is.EqualTo(BookingStatus.Confirmed));
        _inventory.Verify(x => x.ConfirmAsync(_booking.Id, 101, It.IsAny<CancellationToken>()), Times.Exactly(2));
        _uow.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestCase(BookingStatus.Cancelled)]
    [TestCase(BookingStatus.Failed)]
    [TestCase(BookingStatus.Expired)]
    public async Task TerminalStatusReleasesInventoryBeforeSaving(BookingStatus status)
    {
        _inventory.Setup(x => x.ReleaseAsync(_booking.Id, 101, It.IsAny<CancellationToken>()))
            .Callback(() => Assert.That(_booking.Status, Is.EqualTo(BookingStatus.AwaitingPayment)))
            .Returns(Task.CompletedTask);
        await SetStatus(status);
        Assert.That(_booking.Status, Is.EqualTo(status));
        _inventory.Verify(x => x.ReleaseAsync(_booking.Id, 101, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task ConfirmedBookingCanBeCancelledAndReleased()
    {
        _booking.MarkReserved();
        _booking.MarkConfirmed();
        var confirmed = _booking.ConfirmedAtUtc;
        await SetStatus(BookingStatus.Cancelled);
        Assert.That(_booking.Status, Is.EqualTo(BookingStatus.Cancelled));
        Assert.That(_booking.ConfirmedAtUtc, Is.EqualTo(confirmed));
        _inventory.Verify(x => x.ReleaseAsync(_booking.Id, 101, It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestCase(BookingStatus.Confirmed)]
    [TestCase(BookingStatus.Cancelled)]
    [TestCase(BookingStatus.Failed)]
    [TestCase(BookingStatus.Expired)]
    public void InventoryFailureDoesNotPersistStatus(BookingStatus status)
    {
        if (status != BookingStatus.Expired) _booking.MarkReserved();
        _inventory.Setup(x => x.ConfirmAsync(_booking.Id, 101, It.IsAny<CancellationToken>())).ThrowsAsync(new HttpRequestException());
        _inventory.Setup(x => x.ReleaseAsync(_booking.Id, 101, It.IsAny<CancellationToken>())).ThrowsAsync(new HttpRequestException());
        Assert.ThrowsAsync<HttpRequestException>(() => SetStatus(status));
        Assert.That(_booking.ConfirmedAtUtc, Is.Null);
        Assert.That(_booking.Status, Is.EqualTo(status == BookingStatus.Expired ? BookingStatus.AwaitingPayment : BookingStatus.Reserved));
        _uow.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestCase(BookingStatus.Cancelled)]
    [TestCase(BookingStatus.Failed)]
    [TestCase(BookingStatus.Expired)]
    public async Task LateConfirmationCannotReviveTerminalBooking(BookingStatus status)
    {
        await SetStatus(status);
        Assert.CatchAsync<BusinessRuleException>(() => SetStatus(BookingStatus.Confirmed));
        _inventory.Verify(x => x.ConfirmAsync(It.IsAny<Guid>(), It.IsAny<long>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private Task SetStatus(BookingStatus status) =>
        _handler.Handle(new SetBookingStatusCommand(_booking.Id, status, "Test cancellation"), CancellationToken.None);
}
