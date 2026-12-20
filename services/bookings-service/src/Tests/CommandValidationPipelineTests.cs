using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Bookings.Common.ValueObjects;
using BookingService.Api.Middleware;
using BookingService.Application;
using BookingService.Application.Abstractions;
using BookingService.Application.Commands;
using BookingService.Application.Interfaces;
using BookingService.Application.Validation;
using BookingService.Domain.Aggregates.Booking;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;

namespace BookingService.Tests;

public class CommandValidationPipelineTests
{
    [Test]
    public void EmptyIdsAreRejectedBeforeAnyHandlerOrGateway()
    {
        var inventory = new Mock<IInventoryGateway>();
        var payment = new Mock<IPaymentGateway>();
        var pms = new Mock<IPmsGateway>();
        var uow = new Mock<IUnitOfWork>();
        using var services = new ServiceCollection().AddLogging().AddApplication()
            .AddSingleton(inventory.Object).AddSingleton(payment.Object).AddSingleton(pms.Object).AddSingleton(uow.Object)
            .BuildServiceProvider();
        var sender = services.GetRequiredService<ISender>();
        IRequest[] commands = [new ConfirmBookingCommand(Guid.Empty), new CancelBookingCommand(Guid.Empty, "reason"),
            new CreatePaymentCommand(Guid.Empty), new RefundPaymentCommand(Guid.Empty), new ReleaseInventoryCommand(Guid.Empty),
            new ReserveInventoryCommand(Guid.Empty), new RequestPmsConfirmationCommand(Guid.Empty),
            new SetBookingStatusCommand(Guid.Empty, BookingStatus.Reserved),
            new CreateBookingCommand(Guid.Empty, Guid.NewGuid(), new DateOnly(2030, 1, 1), new DateOnly(2030, 1, 2), [], null)];
        foreach (var command in commands)
            Assert.ThrowsAsync<InputValidationException>(() => sender.Send(command));
        Assert.That(inventory.Invocations, Is.Empty);
        Assert.That(payment.Invocations, Is.Empty);
        Assert.That(pms.Invocations, Is.Empty);
        Assert.That(uow.Invocations, Is.Empty);
    }

    [TestCase("reason")]
    [TestCase("status")]
    [TestCase("missing-reason")]
    public void InvalidCommandFieldsAreRejectedBeforeLoadingBooking(string scenario)
    {
        var uow = new Mock<IUnitOfWork>();
        using var services = new ServiceCollection().AddLogging().AddApplication()
            .AddSingleton(uow.Object).AddSingleton(Mock.Of<IInventoryGateway>()).BuildServiceProvider();
        var sender = services.GetRequiredService<ISender>();
        IRequest command = scenario switch {
            "reason" => new CancelBookingCommand(Guid.NewGuid(), "  "),
            "status" => new SetBookingStatusCommand(Guid.NewGuid(), (BookingStatus)999),
            _ => new SetBookingStatusCommand(Guid.NewGuid(), BookingStatus.Cancelled)
        };
        Assert.ThrowsAsync<InputValidationException>(() => sender.Send(command));
        Assert.That(uow.Invocations, Is.Empty);
    }

    [TestCase("dates")]
    [TestCase("nights")]
    [TestCase("item")]
    [TestCase("price")]
    public void InvalidCreationDoesNotCallInventory(string scenario)
    {
        var inventory = new Mock<IInventoryGateway>();
        var uow = new Mock<IUnitOfWork>();
        using var services = new ServiceCollection().AddLogging().AddApplication()
            .AddSingleton(inventory.Object).AddSingleton(uow.Object).BuildServiceProvider();
        var checkIn = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(10));
        var checkOut = scenario == "dates" ? checkIn : checkIn.AddDays(2);
        CreateBookingItem item = scenario == "item" ? null! : new CreateBookingItem(1, 1, 0,
            scenario == "nights" ? 1 : 2, scenario == "price" ? null! : new Money(10, "EUR"));
        var command = new CreateBookingCommand(Guid.NewGuid(), Guid.NewGuid(), checkIn, checkOut, [item], null);
        Assert.ThrowsAsync<InputValidationException>(() => services.GetRequiredService<ISender>().Send(command));
        Assert.That(inventory.Invocations, Is.Empty);
        Assert.That(uow.Invocations, Is.Empty);
    }

    [TestCase(400)]
    [TestCase(404)]
    [TestCase(409)]
    [TestCase(500)]
    public async Task ErrorsAreMappedByMeaning(int expected)
    {
        Exception error = expected switch {
            400 => new InputValidationException("invalid"),
            404 => new BookingNotFoundException(Guid.NewGuid()),
            409 => new Bookings.Common.Exceptions.BusinessRuleException("conflict"),
            _ => new InvalidOperationException("unexpected")
        };
        var middleware = new ExceptionHandlingMiddleware(_ => Task.FromException(error), NullLogger<ExceptionHandlingMiddleware>.Instance);
        await using var services = new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Response.Body = new MemoryStream();
        await middleware.InvokeAsync(context);
        Assert.That(context.Response.StatusCode, Is.EqualTo(expected));
    }
}
