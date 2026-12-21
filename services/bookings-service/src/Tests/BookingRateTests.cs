using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Bookings.Common.Exceptions;
using Bookings.Common.ValueObjects;
using BookingService.Application.Commands;
using BookingService.Infrastructure.Adapters;
using MediatR;
using Microsoft.Extensions.Configuration;
using Moq;
using NUnit.Framework;

namespace BookingService.Tests;

public class BookingRateTests
{
    private sealed class Pricing : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.That(request.RequestUri!.AbsolutePath, Is.EqualTo("/api/pricing/calculate"));
            var body = await request.Content!.ReadAsStringAsync(ct);
            Assert.That(body, Does.Contain("2031-01-01").And.Contain("2031-01-04"));
            return new HttpResponseMessage(HttpStatusCode.OK) {
                Content = JsonContent.Create(new { roomId = 42, currency = "EUR", totalPrice = 310.01m,
                    nightlyAmounts = new[] { 100m, 110.01m, 100m } })
            };
        }
    }

    [Test]
    public async Task OnlyTheExactQuoteCanAcquireInventory()
    {
        var clients = new Mock<IHttpClientFactory>();
        clients.Setup(c => c.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(new Pricing()));
        var behavior = new BookingRateBehavior(clients.Object, new ConfigurationBuilder().Build());
        var day = new DateOnly(2031, 1, 1);
        var calls = 0;
        Task<Unit> Send(decimal[] nights) => behavior.Handle(new CreateBookingCommand(
            Guid.NewGuid(), Guid.NewGuid(), day, day.AddDays(3),
            [new CreateBookingItem(42, 2, 0, 3, new Money(100m), nights)], null),
            _ => { calls++; return Task.FromResult(Unit.Value); }, default);
        Assert.ThrowsAsync<BusinessRuleException>(() => Send(null));
        Assert.ThrowsAsync<BusinessRuleException>(() => Send([100m, 110m, 100m]));
        Assert.ThrowsAsync<BusinessRuleException>(() => Send([100m, 100m, 110.01m]));
        Assert.That(calls, Is.Zero);
        await Send([100m, 110.01m, 100m]);
        Assert.That(calls, Is.EqualTo(1));
    }
}
