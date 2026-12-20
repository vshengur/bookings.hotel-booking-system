using System.Security.Claims;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AutoMapper;
using Bookings.Common.Exceptions;
using BookingService.Api.Controllers;
using BookingService.Api.Middleware;
using BookingService.Application.Commands;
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
        var controller = new BookingController(repo.Object, sender.Object, Mock.Of<IMapper>());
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
        var controller = new BookingController(repo.Object, sender.Object, Mock.Of<IMapper>());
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
        var controller = new BookingController(repo.Object, sender.Object, Mock.Of<IMapper>());
        controller.ControllerContext.HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(
            new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()) }, "test")) };
        Assert.That((await controller.Get(booking.Id)).Result, Is.InstanceOf<NotFoundResult>());
        Assert.That(await controller.Cancel(booking.Id, null), Is.InstanceOf<NotFoundResult>());
        Assert.That(((StatusCodeResult)await controller.Confirm(booking.Id)).StatusCode, Is.EqualTo(403));
        Assert.That(((StatusCodeResult)(await controller.GetByGuest(booking.GuestId)).Result!).StatusCode, Is.EqualTo(403));
    }

    private static Booking NewBooking() => Booking.Create(Guid.NewGuid(), Guid.NewGuid(), new DateOnly(2030, 1, 1), new DateOnly(2030, 1, 2));
}
