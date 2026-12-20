using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using BookingService.Application.DTOs;
using BookingService.Application.Interfaces;
using BookingService.Infrastructure.Adapters;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;

namespace BookingService.Tests;

public class GuestSpendingTests
{
    [TestCase(true)]
    [TestCase(false)]
    public async Task BatchesAreSummedOrUnavailableWithoutPartialResults(bool failLast)
    {
        var ids = Enumerable.Range(0, 501).Select(_ => Guid.NewGuid()).ToArray();
        var calls = 0;
        using var client = new HttpClient(new Handler(async request =>
        {
            Assert.That(request.RequestUri!.AbsolutePath, Is.EqualTo("/internal/payments/totals"));
            var sent = await request.Content!.ReadFromJsonAsync<Guid[]>();
            Assert.That(sent, Is.EqualTo(ids.Skip(calls * 500).Take(500)));
            if (++calls == 2 && failLast) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new[] { new CurrencyTotal("EUR", 1.25m) })
            };
        })) { BaseAddress = new Uri("http://payment-service") };
        var gateway = new PaymentGatewayHttp(client, Mock.Of<IBookingRepository>(),
            NullLogger<PaymentGatewayHttp>.Instance);
        Assert.That(await gateway.GetSpentAsync([], default), Is.Empty);
        var result = await gateway.GetSpentAsync(ids, default);
        Assert.That(calls, Is.EqualTo(2));
        if (failLast) Assert.That(result, Is.Null);
        else Assert.That(result!.Single(), Is.EqualTo(new CurrencyTotal("EUR", 2.50m)));
    }

    [Test]
    public async Task ExportRejectsAnUnrelatedPayment()
    {
        using var client = new HttpClient(new Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
            Content = JsonContent.Create(new[] { new ExportPayment(Guid.NewGuid(), 100, "EUR", "created", DateTime.UtcNow) })
        }))) { BaseAddress = new Uri("http://payment-service") };
        var gateway = new PaymentGatewayHttp(client, Mock.Of<IBookingRepository>(),
            NullLogger<PaymentGatewayHttp>.Instance);
        Assert.That(await gateway.GetPaymentsAsync([Guid.NewGuid()], default), Is.Null);
    }

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => send(request);
    }
}
