using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using PricingService.Application.DTOs;
using PricingService.Application.Services;
using PricingService.Domain.Entities;
using PricingService.Domain.Interfaces;

namespace PricingService.Tests;

public class PricingValidationTests
{
    [Test]
    public void InvalidDatesAreRejectedBeforeDatabaseAccess()
    {
        var uow = new Mock<IUnitOfWork>();
        var service = new Application.Services.PricingService(uow.Object, [], NullLogger<Application.Services.PricingService>.Instance);
        var request = new PriceCalculationRequest { RoomId = 1, CheckIn = DateTime.UtcNow.Date, CheckOut = DateTime.UtcNow.Date };
        Assert.ThrowsAsync<ArgumentException>(() => service.CalculatePriceAsync(request));
        Assert.That(uow.Invocations, Is.Empty);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void MissingAndInactivePricesAreDistinct(bool inactive)
    {
        var repo = new Mock<IRoomPriceRepository>();
        repo.Setup(x => x.GetByRoomIdAsync(1, It.IsAny<CancellationToken>())).ReturnsAsync(inactive ? new RoomPrice { IsActive = false } : null);
        var uow = new Mock<IUnitOfWork>();
        uow.SetupGet(x => x.RoomPrices).Returns(repo.Object);
        var service = new Application.Services.PricingService(uow.Object, [], NullLogger<Application.Services.PricingService>.Instance);
        var request = new PriceCalculationRequest { RoomId = 1, CheckIn = DateTime.UtcNow.Date, CheckOut = DateTime.UtcNow.Date.AddDays(1) };
        if (inactive) Assert.ThrowsAsync<PricingConflictException>(() => service.CalculatePriceAsync(request));
        else Assert.ThrowsAsync<KeyNotFoundException>(() => service.CalculatePriceAsync(request));
    }
}
