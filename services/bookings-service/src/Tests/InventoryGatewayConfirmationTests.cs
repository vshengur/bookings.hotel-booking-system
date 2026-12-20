using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using BookingService.Infrastructure.Adapters;
using BookingService.Domain.Aggregates.Booking;
using BookingService.Infrastructure.Messaging.MassTransit;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace BookingService.Tests;

[TestFixture]
public class InventoryGatewayConfirmationTests
{
    [Test]
    public void HoldPeriodValidatesConfigurationAndAccountsForElapsedTime()
    {
        Assert.That(HoldPeriod.Parse(null).Minutes, Is.EqualTo(15));
        Assert.That(HoldPeriod.Parse("1").Minutes, Is.EqualTo(1));
        Assert.That(HoldPeriod.Parse("1440").Minutes, Is.EqualTo(1440));
        foreach (var value in new[] { "", "-1", "0", "1441", "2.5", "x" })
            Assert.Catch(() => HoldPeriod.Parse(value));
        var now = DateTime.UtcNow;
        Assert.That(BookingStateMachine.RemainingDelay(now.AddSeconds(41.3), now), Is.EqualTo(TimeSpan.FromSeconds(42)));
        Assert.That(BookingStateMachine.RemainingDelay(now.AddSeconds(-1), now), Is.EqualTo(TimeSpan.FromSeconds(1)));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ReserveVerifiesThePersistedDeadline(bool matching)
    {
        var deadline = new DateTime(2030, 1, 1, 12, 5, 0, DateTimeKind.Utc);
        using var client = new HttpClient(new StubHandler(async request =>
        {
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            Assert.That(json.RootElement.GetProperty("reserved_until").GetDateTime(), Is.EqualTo(deadline));
            var result = new { reserved_until = matching ? deadline : deadline.AddMinutes(1) };
            return new HttpResponseMessage(HttpStatusCode.Created) { Content = System.Net.Http.Json.JsonContent.Create(result) };
        })) { BaseAddress = new Uri("http://room-service") };
        var gateway = new RoomServiceInventoryGateway(client, NullLogger<RoomServiceInventoryGateway>.Instance);
        var day = DateOnly.FromDateTime(deadline);
        Task Reserve() => gateway.ReserveAsync(Guid.NewGuid(), 101, day, day.AddDays(1), deadline, CancellationToken.None);
        if (matching) await Reserve();
        else Assert.ThrowsAsync<Bookings.Common.Exceptions.BusinessRuleException>(async () => await Reserve());
    }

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
