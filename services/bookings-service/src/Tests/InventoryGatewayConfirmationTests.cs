using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using BookingService.Infrastructure.Adapters;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace BookingService.Tests;

[TestFixture]
public class InventoryGatewayConfirmationTests
{
    [TestCase(HttpStatusCode.OK)]
    [TestCase(HttpStatusCode.Conflict)]
    [TestCase(HttpStatusCode.InternalServerError)]
    public async Task ConfirmationUsesRoomContractAndPropagatesFailures(HttpStatusCode status)
    {
        var bookingId = Guid.NewGuid();
        using var client = new HttpClient(new StubHandler(async request =>
        {
            Assert.That(request.Method, Is.EqualTo(HttpMethod.Post));
            Assert.That(request.RequestUri!.AbsolutePath, Is.EqualTo("/api/rooms/101/confirm"));
            Assert.That(await request.Content!.ReadAsStringAsync(), Does.Contain($"\"booking_reference\":\"{bookingId}\""));
            return new HttpResponseMessage(status) { Content = new StringContent("hold confirmation result") };
        })) { BaseAddress = new Uri("http://room-service") };
        var gateway = new RoomServiceInventoryGateway(client, NullLogger<RoomServiceInventoryGateway>.Instance);
        if (status == HttpStatusCode.Conflict)
            Assert.ThrowsAsync<HoldUnavailableException>(() => gateway.ConfirmAsync(bookingId, 101, CancellationToken.None));
        else if (status == HttpStatusCode.InternalServerError)
            Assert.ThrowsAsync<HttpRequestException>(() => gateway.ConfirmAsync(bookingId, 101, CancellationToken.None));
        else
            await gateway.ConfirmAsync(bookingId, 101, CancellationToken.None);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request);
    }
}
