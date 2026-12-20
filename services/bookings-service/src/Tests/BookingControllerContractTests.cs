using System.Security.Claims;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AutoMapper;
using Bookings.Common.Exceptions;
using Bookings.Guests;
using BookingService.Application.DTOs;
using BookingService.Api.Controllers;
using BookingService.Api.Middleware;
using BookingService.Application.Commands;
using BookingService.Application.Abstractions;
using BookingService.Application.Interfaces;
using BookingService.Domain.Aggregates.Booking;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;

namespace BookingService.Tests;

public class BookingControllerContractTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task ConfirmReservedAndRepeatedConfirmedReturnsNoContent(bool alreadyConfirmed)
    {
        var booking = NewBooking();
        booking.MarkAwaitingPayment();
        booking.MarkReserved();
        if (alreadyConfirmed) booking.MarkConfirmed();
        var repo = new Mock<IBookingRepository>();
        repo.Setup(x => x.GetAsync(booking.Id, It.IsAny<CancellationToken>())).ReturnsAsync(booking);
        var sender = new Mock<ISender>();
        var controller = new BookingController(repo.Object, sender.Object, Mock.Of<IMapper>(), Mock.Of<IGuestDirectory>(), Mock.Of<IGuestSpending>(MockBehavior.Strict));
        controller.ControllerContext.HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Role, "admin") }, "test")) };
        Assert.That(await controller.Confirm(booking.Id), Is.InstanceOf<NoContentResult>());
        sender.Verify(x => x.Send(It.Is<ConfirmBookingCommand>(c => c.BookingId == booking.Id), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task InvalidCancellationBecomesHttpConflict()
    {
        var booking = NewBooking();
        booking.MarkCancelled("first");
        var repo = new Mock<IBookingRepository>();
        repo.Setup(x => x.GetAsync(booking.Id, It.IsAny<CancellationToken>())).ReturnsAsync(booking);
        var sender = new Mock<ISender>();
        sender.Setup(x => x.Send(It.IsAny<CancelBookingCommand>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new BusinessRuleException("Booking is already finalised"));
        var controller = new BookingController(repo.Object, sender.Object, Mock.Of<IMapper>(), Mock.Of<IGuestDirectory>(), Mock.Of<IGuestSpending>(MockBehavior.Strict));
        controller.ControllerContext.HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Role, "admin") }, "test")) };
        var middleware = new ExceptionHandlingMiddleware(async _ => await controller.Cancel(booking.Id, new CancelBookingRequest("again")), NullLogger<ExceptionHandlingMiddleware>.Instance);
        await using var services = new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Response.Body = new MemoryStream();
        await middleware.InvokeAsync(context);
        Assert.That(context.Response.StatusCode, Is.EqualTo(StatusCodes.Status409Conflict));
    }

    [Test]
    public async Task GuestCannotReadCancelOrConfirmAnotherBooking()
    {
        var booking = NewBooking();
        var repo = new Mock<IBookingRepository>();
        repo.Setup(x => x.GetAsync(booking.Id, It.IsAny<CancellationToken>())).ReturnsAsync(booking);
        var sender = new Mock<ISender>(MockBehavior.Strict);
        var guests = new Mock<IGuestDirectory>(MockBehavior.Strict);
        var controller = new BookingController(repo.Object, sender.Object, Mock.Of<IMapper>(), guests.Object, Mock.Of<IGuestSpending>(MockBehavior.Strict));
        controller.ControllerContext.HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(
            new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()) }, "test")) };
        Assert.That((await controller.Get(booking.Id)).Result, Is.InstanceOf<NotFoundResult>());
        Assert.That((await controller.Get(booking.Id, true)).Result, Is.InstanceOf<NotFoundResult>());
        guests.VerifyNoOtherCalls();
        Assert.That(await controller.Cancel(booking.Id, null), Is.InstanceOf<NotFoundResult>());
        Assert.That(((StatusCodeResult)await controller.Confirm(booking.Id)).StatusCode, Is.EqualTo(403));
        Assert.That(((StatusCodeResult)(await controller.GetByGuest(booking.GuestId)).Result!).StatusCode, Is.EqualTo(403));
        Assert.That(((StatusCodeResult)(await controller.History(booking.GuestId)).Result!).StatusCode, Is.EqualTo(403));
        repo.Verify(x => x.GetHistoryAsync(It.IsAny<Guid>(), It.IsAny<DateOnly>(), It.IsAny<int>(),
            It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestCase(0, 20)]
    [TestCase(1, 0)]
    [TestCase(1, 101)]
    [TestCase(int.MaxValue, 20)]
    public async Task HistoryRejectsInvalidPagination(int page, int pageSize)
    {
        var id = Guid.NewGuid();
        var controller = new BookingController(Mock.Of<IBookingRepository>(MockBehavior.Strict),
            Mock.Of<ISender>(), Mock.Of<IMapper>(), Mock.Of<IGuestDirectory>(), Mock.Of<IGuestSpending>(MockBehavior.Strict));
        controller.ControllerContext.HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(
            new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, id.ToString()) }, "test")) };
        Assert.That((await controller.History(id, page, pageSize)).Result, Is.InstanceOf<BadRequestObjectResult>());
        Assert.That((await controller.GetByGuest(id, page, pageSize)).Result, Is.InstanceOf<BadRequestObjectResult>());
    }

    [TestCase("found")]
    [TestCase("missing")]
    [TestCase("unavailable")]
    public async Task OnlyRequestedDetailsLookUpTheStoredOwner(string status)
    {
        var booking = NewBooking();
        var repo = new Mock<IBookingRepository>();
        repo.Setup(x => x.GetAsync(booking.Id, It.IsAny<CancellationToken>())).ReturnsAsync(booking);
        var mapper = new Mock<IMapper>();
        mapper.Setup(x => x.Map<BookingDto>(booking)).Returns(new BookingDto { Id = booking.Id });
        var guests = new Mock<IGuestDirectory>(MockBehavior.Strict);
        guests.Setup(x => x.LookupAsync(booking.GuestId, It.IsAny<CancellationToken>())).ReturnsAsync(status);
        var controller = new BookingController(repo.Object, Mock.Of<ISender>(), mapper.Object, guests.Object, Mock.Of<IGuestSpending>(MockBehavior.Strict));
        controller.ControllerContext.HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(
            new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, booking.GuestId.ToString()) }, "test")) };
        var plain = (OkObjectResult)(await controller.Get(booking.Id)).Result!;
        Assert.That(((BookingDto)plain.Value!).GuestContact, Is.Null);
        guests.VerifyNoOtherCalls();
        var details = (OkObjectResult)(await controller.Get(booking.Id, true)).Result!;
        Assert.That(((BookingDto)details.Value!).GuestContact, Is.EqualTo(status));
        guests.Verify(x => x.LookupAsync(booking.GuestId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task ExportUsesOnlyTheSignedInSubjectEvenForAnAdministrator()
    {
        var booking = NewBooking();
        var repo = new Mock<IBookingRepository>(MockBehavior.Strict);
        var payments = new Mock<IGuestSpending>(MockBehavior.Strict);
        var api = new BookingController(repo.Object, Mock.Of<ISender>(), Mock.Of<IMapper>(),
            Mock.Of<IGuestDirectory>(), payments.Object);
        api.ControllerContext.HttpContext = new DefaultHttpContext();
        Assert.That(await api.Export(), Is.InstanceOf<UnauthorizedResult>());
        api.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(new[] {
            new Claim(ClaimTypes.Role, "admin"),
            new Claim(ClaimTypes.NameIdentifier, booking.GuestId.ToString()) }, "test"));
        api.HttpContext.Request.QueryString = new QueryString("?guestId=" + Guid.NewGuid());
        repo.Setup(r => r.GetByGuestAsync(booking.GuestId, 1, int.MaxValue, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { booking });
        payments.SetupSequence(p => p.GetPaymentsAsync(
            It.Is<Guid[]>(ids => ids.Length == 1 && ids[0] == booking.Id), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<ExportPayment>()).ReturnsAsync((System.Collections.Generic.IReadOnlyList<ExportPayment>)null);
        Assert.That(await api.Export(), Is.InstanceOf<OkObjectResult>());
        Assert.That(((StatusCodeResult)await api.Export()).StatusCode, Is.EqualTo(503));
    }

    private static Booking NewBooking() => Booking.Create(Guid.NewGuid(), Guid.NewGuid(), new DateOnly(2030, 1, 1), new DateOnly(2030, 1, 2));
}
