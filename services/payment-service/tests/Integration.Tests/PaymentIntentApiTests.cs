using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bookings.Guests;
using Microsoft.AspNetCore.Hosting;
using Moq;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;

using PaymentService.Application.DTOs;
using PaymentService.Application.Messages;
using PaymentService.Infrastructure.Persistence;

using NUnit.Framework;

namespace Integration.Tests;

[TestFixture]
public sealed class PaymentIntentApiTests
{
    private PaymentApiWebApplicationFactory _factory = null!;
    private HttpClient _client = null!;

    [SetUp]
    public void SetUp()
    {
        _factory = new PaymentApiWebApplicationFactory();
        _client = _factory.CreateClient();
        _client.DefaultRequestHeaders.Add("X-Service-Key", "integration-only");
        _factory.ResetHarness();
    }

    [Test]
    public async Task SimulatedUnpaidIntentNeedsNoProviderOrRefund()
    {
        using var app = _factory.WithWebHostBuilder(builder => builder.UseSetting("Payment:EnablePspSimulation", "true"));
        using var client = app.CreateClient();
        client.DefaultRequestHeaders.Add("X-Service-Key", "integration-only");
        var id = Guid.NewGuid();
        var created = await client.PostAsJsonAsync("/payment/intent", new CreatePaymentIntentRequest(id, 100, "EUR"));
        Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.Accepted));
        Assert.That(_factory.PspHandler.CreateIntentCalls, Is.Zero);
        var refund = await client.PostAsync($"/payment/refund/{id}", null);
        Assert.That(refund.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        var repeat = await client.PostAsync($"/payment/refund/{id}", null);
        Assert.That(repeat.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentDbContext>();
        Assert.That((await db.PaymentIntents.SingleAsync()).Status, Is.EqualTo("cancelled"));
        Assert.That(await db.WebhookEvents.CountAsync(), Is.Zero);
    }

    private sealed class BookingDetails(Guid owner) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.That(request.RequestUri!.Query, Is.Empty, "Payment authorization must not trigger a second lookup.");
            return Task.FromResult(request.Headers.Authorization?.Parameter == "owner"
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { guestId = owner, status = "AwaitingPayment" }) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    [TestCase("found")]
    [TestCase("unavailable")]
    [TestCase("missing")]
    public async Task ContactRequiresAnAuthorizedExistingIntentAndIgnoresClientGuestId(string status)
    {
        var owner = Guid.NewGuid();
        var guests = new Mock<IGuestDirectory>(MockBehavior.Strict);
        guests.Setup(x => x.LookupAsync(owner, It.IsAny<CancellationToken>())).ReturnsAsync(status);
        using var app = _factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.AddSingleton(guests.Object);
            services.AddHttpClient(string.Empty).ConfigurePrimaryHttpMessageHandler(() => new BookingDetails(owner));
        }));
        using var client = app.CreateClient();
        const string url = "/payment/intent?includeContact=true";
        var id = Guid.NewGuid();
        var payload = new { bookingId = id, guestId = Guid.NewGuid(), amount = 100, currency = "EUR" };
        client.DefaultRequestHeaders.Authorization = new("Bearer", "owner");
        Assert.That((await client.PostAsJsonAsync(url, payload)).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        client.DefaultRequestHeaders.Add("X-Service-Key", "integration-only");
        Assert.That((await client.PostAsJsonAsync(url, payload)).StatusCode, Is.EqualTo(HttpStatusCode.Accepted));
        Assert.That((await client.PostAsJsonAsync(url, payload)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        client.DefaultRequestHeaders.Remove("X-Service-Key");
        client.DefaultRequestHeaders.Authorization = new("Bearer", "other");
        Assert.That((await client.PostAsJsonAsync(url, payload)).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        client.DefaultRequestHeaders.Authorization = new("Bearer", "owner");
        Assert.That((await client.PostAsJsonAsync("/payment/intent", payload)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        guests.VerifyNoOtherCalls();
        var result = await client.PostAsJsonAsync(url, payload);
        Assert.That(result.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await result.Content.ReadFromJsonAsync<CreatePaymentIntentResponse>())!.GuestContact, Is.EqualTo(status));
        guests.Verify(x => x.LookupAsync(owner, It.IsAny<CancellationToken>()), Times.Once);
    }

    [TearDown]
    public void TearDown()
    {
        _client?.Dispose();
        _factory?.Dispose();
    }

    [Test]
    public async Task CreateIntent_HappyPath_ShouldReturnAccepted_AndPublishEvent()
    {
        var bookingId = Guid.NewGuid();
        var request = new CreatePaymentIntentRequest(bookingId, 25999, "eur");

        var response = await _client.PostAsJsonAsync("/payment/intent", request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Accepted));

        var body = await response.Content.ReadFromJsonAsync<CreatePaymentIntentResponse>();
        Assert.That(body, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(body!.BookingId, Is.EqualTo(bookingId));
            Assert.That(body.Amount, Is.EqualTo(25999));
            Assert.That(body.Currency, Is.EqualTo("EUR"));
            Assert.That(body.Status, Is.EqualTo("created"));
        });

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentDbContext>();
        var saved = await db.PaymentIntents.SingleAsync(x => x.BookingId == bookingId);
        Assert.Multiple(() =>
        {
            Assert.That(saved.Amount, Is.EqualTo(25999));
            Assert.That(saved.Currency, Is.EqualTo("EUR"));
            Assert.That(saved.Status, Is.EqualTo("created"));
            Assert.That(saved.ProviderRef, Is.EqualTo("psp_intent_test_1"));
        });

        Assert.That(_factory.PspHandler.CreateIntentCalls, Is.EqualTo(1));
        Assert.That(_factory.PublishedMessages.Count, Is.EqualTo(1));
        Assert.That(_factory.PublishedMessages.Single(), Is.TypeOf<PaymentIntentCreated>());
    }

    [Test]
    public async Task CreateIntent_SameBookingIdTwice_ShouldReturnExistingIntentWith200()
    {
        var bookingId = Guid.NewGuid();
        var request = new CreatePaymentIntentRequest(bookingId, 12000, "EUR");

        var first = await _client.PostAsJsonAsync("/payment/intent", request);
        var second = await _client.PostAsJsonAsync("/payment/intent", request);

        Assert.Multiple(() =>
        {
            Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.Accepted));
            Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });

        var firstBody = await first.Content.ReadFromJsonAsync<CreatePaymentIntentResponse>();
        var secondBody = await second.Content.ReadFromJsonAsync<CreatePaymentIntentResponse>();
        Assert.That(firstBody, Is.Not.Null);
        Assert.That(secondBody, Is.Not.Null);
        Assert.That(secondBody!.IntentId, Is.EqualTo(firstBody!.IntentId));
        Assert.That(_factory.PspHandler.CreateIntentCalls, Is.EqualTo(1));
    }

    [Test]
    public async Task CreateIntent_InvalidPayload_ShouldReturnBadRequest()
    {
        var request = new CreatePaymentIntentRequest(Guid.Empty, 0, "XXX");

        var response = await _client.PostAsJsonAsync("/payment/intent", request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    public async Task CreateIntent_WhenPspUnavailable_ShouldReturn503_AndMarkIntentFailed()
    {
        _factory.PspHandler.ThrowOnCreateIntent = true;
        var bookingId = Guid.NewGuid();
        var request = new CreatePaymentIntentRequest(bookingId, 3400, "EUR");

        var response = await _client.PostAsJsonAsync("/payment/intent", request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));

        var payload = await response.Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(payload);
        var retryAfter = json.RootElement.TryGetProperty("retryAfterSeconds", out var camel)
            ? camel.GetInt32()
            : json.RootElement.GetProperty("RetryAfterSeconds").GetInt32();
        Assert.That(retryAfter, Is.EqualTo(5));

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentDbContext>();
        var saved = await db.PaymentIntents.SingleAsync(x => x.BookingId == bookingId);
        Assert.That(saved.Status, Is.EqualTo("failed"));
        Assert.That(_factory.PublishedMessages.Count, Is.EqualTo(0));
    }
}
