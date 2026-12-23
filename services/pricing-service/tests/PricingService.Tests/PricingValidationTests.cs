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
    public async Task CalendarSplitsMergesAndRestoresNightsWithoutRoundingTheTotal()
    {
        var room = new RoomPrice { Id = 6, RoomId = 42, BasePrice = 90.50m };
        var uow = new Mock<IUnitOfWork>();
        uow.Setup(x => x.RoomPrices.GetByIdAsync(6, It.IsAny<CancellationToken>())).ReturnsAsync(room);
        uow.Setup(x => x.RoomPrices.GetByRoomIdAsync(42, It.IsAny<CancellationToken>())).ReturnsAsync(room);
        var service = new Application.Services.PricingService(uow.Object, [], NullLogger<Application.Services.PricingService>.Instance);
        var first = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(10));
        Task<RoomPriceDto> Change(int start, int end, decimal? amount, long revision) =>
            service.ChangeCalendarAsync(6, new CalendarChange {
                Start = first.AddDays(start), End = first.AddDays(end), Amount = amount, Revision = revision
            });
        Assert.ThrowsAsync<ArgumentException>(() => Change(1, 1, 20m, 0));
        Assert.ThrowsAsync<ArgumentException>(() => Change(0, 1, 1.001m, 0));
        await Change(0, 3, 100.01m, 0);
        Assert.ThrowsAsync<PricingConflictException>(() => Change(1, 2, 20m, 0));
        Assert.That((await Change(1, 2, 120m, 1)).Periods, Has.Count.EqualTo(3));
        Assert.That((await Change(1, 2, 100.01m, 2)).Periods, Has.Count.EqualTo(1));
        Assert.That((await Change(1, 2, null, 3)).Periods, Has.Count.EqualTo(2));
        var price = await service.CalculatePriceAsync(new() {
            RoomId = 42, CheckIn = first.ToDateTime(TimeOnly.MinValue), CheckOut = first.AddDays(3).ToDateTime(TimeOnly.MinValue)
        });
        Assert.That(price.NightlyAmounts, Is.EqualTo(new[] {100.01m, 90.50m, 100.01m}));
        Assert.That(price.TotalPrice, Is.EqualTo(290.52m));
        Assert.That((await Change(0, 3, null, 4)).Periods, Is.Empty);
    }

    [Test]
    public async Task BatchValidatesAllRoomsBeforeWritingAndSavesOnce()
    {
        var uow = new Mock<IUnitOfWork>();
        var repo = new Mock<IRoomPriceRepository>();
        uow.SetupGet(x => x.RoomPrices).Returns(repo.Object);
        var service = new Application.Services.PricingService(uow.Object, [], NullLogger<Application.Services.PricingService>.Instance);
        var rooms = Enumerable.Range(1, 101).Select(i => new RateUnit(i, "Twin")).ToArray();
        Task Save(RateUnit[] units) => service.CreateMissingRatesAsync(units,
            units.Select(r => new RequestedRate(r.Id, 23.99m)).ToArray(), CancellationToken.None);
        Assert.ThrowsAsync<ArgumentException>(() => service.CreateMissingRatesAsync(rooms[..2],
            [new(1, 20), new(2, 0.001m)], CancellationToken.None));
        Assert.ThrowsAsync<ArgumentException>(() => service.CreateMissingRatesAsync(rooms[..2],
            [new(1, 20), new(3, 15)], CancellationToken.None));
        Assert.ThrowsAsync<ArgumentException>(() => Save([]));
        Assert.ThrowsAsync<ArgumentException>(() => Save(rooms));
        Assert.ThrowsAsync<ArgumentException>(() => Save([rooms[0], rooms[0]]));
        repo.SetupSequence(x => x.AnyActiveAsync(It.IsAny<long[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true).ReturnsAsync(false);
        Assert.ThrowsAsync<PricingConflictException>(() => Save(rooms[..2]));
        repo.Verify(x => x.AddAsync(It.IsAny<RoomPrice>(), It.IsAny<CancellationToken>()), Times.Never);
        await Save(rooms[..100]);
        repo.Verify(x => x.AddAsync(It.Is<RoomPrice>(p => p.BasePrice == 23.99m && p.Currency == "EUR" && p.IsActive),
            It.IsAny<CancellationToken>()), Times.Exactly(100));
        uow.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestCase("0")]
    [TestCase("-1")]
    [TestCase("0.001")]
    [TestCase("100000000")]
    public void InvalidNightlyRatesAreRejectedOnBothWrites(string value)
    {
        var uow = new Mock<IUnitOfWork>();
        var service = new Application.Services.PricingService(uow.Object, [], NullLogger<Application.Services.PricingService>.Instance);
        var amount = decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.ThrowsAsync<ArgumentException>(() => service.CreateRoomPriceAsync(new()
            { RoomId = 42, RoomType = "Twin", BasePrice = amount, ValidFrom = DateTime.UtcNow }));
        Assert.ThrowsAsync<ArgumentException>(() => service.UpdateRoomPriceAsync(1, new()
            { BasePrice = amount, ValidFrom = DateTime.UtcNow }));
        Assert.That(uow.Invocations, Is.Empty);
    }

    [Test]
    public void DuplicateActiveRateIsRejected()
    {
        var uow = new Mock<IUnitOfWork>();
        uow.Setup(x => x.RoomPrices.GetByRoomIdAsync(42, It.IsAny<CancellationToken>())).ReturnsAsync(new RoomPrice());
        var service = new Application.Services.PricingService(uow.Object, [], NullLogger<Application.Services.PricingService>.Instance);
        Assert.ThrowsAsync<PricingConflictException>(() => service.CreateRoomPriceAsync(new()
            { RoomId = 42, RoomType = "Twin", BasePrice = 123.45m, ValidFrom = DateTime.UtcNow }));
    }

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
