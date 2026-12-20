using System.Net;
using Bookings.Guests;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using PaymentService.Application.Messages;
using PaymentService.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using PaymentService.API.Services;
using Microsoft.Extensions.Logging.Abstractions;
using MassTransit;
using Moq;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using FluentValidation;
using PaymentService.API.Controllers;
using PaymentService.Application.Configuration;
using PaymentService.Application.DTOs;
using PaymentService.Infrastructure.PSPClient;

namespace Integration.Tests;

public class WebhookTests
{
    private sealed class BookingHandler(Guid ownerBooking, string status, int remainingSeconds) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var allowed = request.RequestUri?.AbsolutePath == $"/api/booking/{ownerBooking}" &&
                request.Headers.Authorization?.Parameter == "owner";
            return Task.FromResult(new HttpResponseMessage(allowed ? HttpStatusCode.OK : HttpStatusCode.NotFound)
            {
                Content = JsonContent.Create(new { status, paymentExpiresAt = DateTimeOffset.UtcNow.AddSeconds(remainingSeconds) })
            });
        }
    }

    private static void SetCaller(PaymentController controller, Guid id, string caller, string status = "AwaitingPayment", int remainingSeconds = 600)
    {
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(x => x.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(new BookingHandler(id, status, remainingSeconds)));
        var services = new Mock<IServiceProvider>();
        services.Setup(x => x.GetService(typeof(IHttpClientFactory))).Returns(factory.Object);
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = services.Object };
        context.Request.Headers.Authorization = "Bearer " + caller;
        controller.ControllerContext.HttpContext = context;
    }

    [Test]
    public async Task SimulationIsUnavailableOutsideDevelopment()
    {
        using var factory = new PaymentApiWebApplicationFactory();
        using var client = factory.CreateClient();
        Assert.That((await client.PostAsync($"/payment/simulate/{Guid.NewGuid()}", null)).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    [Test]
    public async Task EnabledDevelopmentSimulationUsesIdempotentOutbox()
    {
        using var factory = new PaymentApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var id = Guid.NewGuid();
        client.DefaultRequestHeaders.Add("X-Service-Key", "integration-only");
        var created = await client.PostAsJsonAsync("/payment/intent", new CreatePaymentIntentRequest(id, 100, "EUR"));
        client.DefaultRequestHeaders.Remove("X-Service-Key");
        Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.Accepted));
        using var scope = factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var environment = new Mock<IWebHostEnvironment>();
        environment.SetupGet(x => x.EnvironmentName).Returns("Development");
        var controller = new PaymentController(sp.GetRequiredService<IPaymentIntentService>(),
            sp.GetRequiredService<PaymentDbContext>(), sp.GetRequiredService<IPublishEndpoint>(),
            sp.GetRequiredService<PaymentServiceProviderClient>(), sp.GetRequiredService<IValidator<CreatePaymentIntentRequest>>(),
            Options.Create(new PspSettings()), Options.Create(new PaymentSettings { EnablePspSimulation = true }), environment.Object,
            sp.GetRequiredService<PaymentOutcomeService>(), Mock.Of<IGuestDirectory>());
        SetCaller(controller, id, "other");
        Assert.That(((StatusCodeResult)await controller.SimulatePayment(id, CancellationToken.None)).StatusCode, Is.EqualTo(403));
        foreach (var status in new[] { "Cancelled", "Failed", "Confirmed", "Expired" })
        {
            SetCaller(controller, id, "owner", status);
            Assert.That(await controller.SimulatePayment(id, CancellationToken.None), Is.InstanceOf<ConflictResult>());
        }
        SetCaller(controller, id, "owner", remainingSeconds: -1);
        Assert.That(await controller.SimulatePayment(id, CancellationToken.None), Is.InstanceOf<ConflictResult>());
        SetCaller(controller, id, "owner");
        Assert.That(await controller.SimulatePayment(id, CancellationToken.None), Is.InstanceOf<OkResult>());
        SetCaller(controller, id, "owner", "Confirmed");
        Assert.That(await controller.SimulatePayment(id, CancellationToken.None), Is.InstanceOf<OkResult>());
        Assert.That(await controller.SimulatePayment(id, CancellationToken.None, "expired_card"), Is.InstanceOf<ConflictResult>());
        Assert.That(await sp.GetRequiredService<PaymentDbContext>().WebhookEvents.CountAsync(), Is.EqualTo(1));
    }

    [TestCase("success", "Succeeded")]
    [TestCase("insufficient_funds", "Failed")]
    [TestCase("expired_card", "Failed")]
    [TestCase("bank_unavailable", null)]
    [TestCase("unknown", null)]
    public async Task SimulationScenariosProduceExpectedOutcome(string scenario, string? expectedStatus)
    {
        using var factory = new PaymentApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var id = Guid.NewGuid();
        client.DefaultRequestHeaders.Add("X-Service-Key", "integration-only");
        Assert.That((await client.PostAsJsonAsync("/payment/intent", new CreatePaymentIntentRequest(id, 100, "EUR"))).StatusCode, Is.EqualTo(HttpStatusCode.Accepted));
        client.DefaultRequestHeaders.Remove("X-Service-Key");
        using var scope = factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var environment = new Mock<IWebHostEnvironment>();
        environment.SetupGet(x => x.EnvironmentName).Returns("Development");
        var controller = new PaymentController(sp.GetRequiredService<IPaymentIntentService>(),
            sp.GetRequiredService<PaymentDbContext>(), sp.GetRequiredService<IPublishEndpoint>(),
            sp.GetRequiredService<PaymentServiceProviderClient>(), sp.GetRequiredService<IValidator<CreatePaymentIntentRequest>>(),
            Options.Create(new PspSettings()), Options.Create(new PaymentSettings { EnablePspSimulation = true }), environment.Object,
            sp.GetRequiredService<PaymentOutcomeService>(), Mock.Of<IGuestDirectory>());
        SetCaller(controller, id, "owner");
        var result = await controller.SimulatePayment(id, CancellationToken.None, scenario);
        if (expectedStatus is not null) Assert.That(result, Is.InstanceOf<OkResult>());
        else if (scenario == "unknown") Assert.That(result, Is.InstanceOf<BadRequestObjectResult>());
        else Assert.That(((ObjectResult)result).StatusCode, Is.EqualTo(503));
        var events = await sp.GetRequiredService<PaymentDbContext>().WebhookEvents.ToListAsync();
        Assert.That(events.Count, Is.EqualTo(expectedStatus is null ? 0 : 1));
        if (expectedStatus is not null) Assert.That(events[0].Status, Is.EqualTo(expectedStatus));
        var intent = await sp.GetRequiredService<PaymentDbContext>().PaymentIntents.AsNoTracking().SingleAsync();
        Assert.That(intent.Status, Is.EqualTo(expectedStatus?.ToLowerInvariant() ?? "created"));
    }

    [Test]
    public async Task TotalsRequireServiceKeyAndExcludeOtherBookingsRefundsAndPendingPayments()
    {
        using var factory = new PaymentApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var ids = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToArray();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentDbContext>();
        foreach (var (index, status) in new[] { (0, "succeeded"), (1, "refunded"), (2, "created"),
            (3, "succeeded"), (4, "succeeded") })
            db.PaymentIntents.Add(new PaymentIntent { Id = Guid.NewGuid(), BookingId = ids[index],
                Amount = 1234, Currency = index == 3 ? "USD" : "EUR", Status = status });
        await db.SaveChangesAsync();

        const string export = "/internal/payments/export";
        Assert.That((await client.PostAsJsonAsync(export, ids)).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        const string route = "/internal/payments/totals";
        Assert.That((await client.PostAsJsonAsync(route, ids)).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        client.DefaultRequestHeaders.Add("X-Service-Key", "integration-only");
        using var data = await client.PostAsJsonAsync(export, ids.Take(4));
        data.EnsureSuccessStatusCode();
        Assert.That(data.Headers.CacheControl?.NoStore, Is.True);
        var rows = await data.Content.ReadFromJsonAsync<System.Text.Json.JsonElement[]>();
        Assert.That(rows!.Select(r => r.GetProperty("bookingId").GetGuid()), Is.EquivalentTo(ids.Take(4)));
        Assert.That(rows!.All(r => r.GetProperty("amountMinor").GetInt64() == 1234 && !r.TryGetProperty("providerRef", out _)), Is.True);
        Assert.That((await client.PostAsJsonAsync(export, new Guid[501])).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That((await client.PostAsJsonAsync(route, new Guid[501])).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        using var response = await client.PostAsJsonAsync(route, new[] { ids[0], ids[1], ids[2], ids[3], ids[0] });
        response.EnsureSuccessStatusCode();
        var totals = await response.Content.ReadFromJsonAsync<Total[]>();
        Assert.That(totals, Is.EquivalentTo(new[] { new Total("EUR", 12.34m), new Total("USD", 12.34m) }));
    }

    private record Total(string Currency, decimal Amount);

    private static async Task<Guid> CreateIntent(HttpClient client)
    {
        var id = Guid.NewGuid();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/payment/intent")
        {
            Content = JsonContent.Create(new CreatePaymentIntentRequest(id, 100, "EUR"))
        };
        request.Headers.Add("X-Service-Key", "integration-only");
        Assert.That((await client.SendAsync(request)).StatusCode, Is.EqualTo(HttpStatusCode.Accepted));
        return id;
    }

    [Test]
    public async Task RepeatedSimulatedRefundPublishesOnlyOnce()
    {
        using var factory = new PaymentApiWebApplicationFactory();
        using var app = factory.WithWebHostBuilder(builder => builder.UseSetting("Payment:EnablePspSimulation", "true"));
        using var client = app.CreateClient();
        var bookingId = await CreateIntent(client);
        using var request = Signed(System.Text.Json.JsonSerializer.Serialize(new { eventId = Guid.NewGuid(), bookingId, status = "succeeded" }));
        Assert.That((await client.SendAsync(request)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        client.DefaultRequestHeaders.Add("X-Service-Key", "integration-only");
        for (var i = 0; i < 2; ++i)
            Assert.That((await client.PostAsync($"/payment/refund/{bookingId}", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(factory.PublishedMessages.OfType<PaymentStatusChanged>().Count(x =>
            x.BookingId == bookingId && x.Status == "Refunded"), Is.EqualTo(1));
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentDbContext>();
        Assert.That((await db.PaymentIntents.SingleAsync()).Status, Is.EqualTo("refunded"));
    }

    [Test]
    public async Task SignedCallbackBeforeIntentAsksForRetryWithoutPublishing()
    {
        using var factory = new PaymentApiWebApplicationFactory();
        using var client = factory.CreateClient();
        using var request = Signed(System.Text.Json.JsonSerializer.Serialize(new { eventId = "early", bookingId = Guid.NewGuid(), status = "succeeded" }));
        Assert.That((await client.SendAsync(request)).StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        using var scope = factory.Services.CreateScope();
        Assert.That(await scope.ServiceProvider.GetRequiredService<PaymentDbContext>().WebhookEvents.CountAsync(), Is.Zero);
    }

    [TestCase("succeeded", true)]
    [TestCase("failed", true)]
    [TestCase("unknown", false)]
    public async Task SignedWebhookValidatesStatus(string status, bool valid)
    {
        using var factory = new PaymentApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var body = $"{{\"eventId\":\"{Guid.NewGuid()}\",\"bookingId\":\"{await CreateIntent(client)}\",\"status\":\"{status}\"}}";
        using var request = Signed(body);
        var response = await client.SendAsync(request);
        Assert.That(response.StatusCode, Is.EqualTo(valid ? HttpStatusCode.OK : HttpStatusCode.BadRequest));
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentDbContext>();
        Assert.That(await db.WebhookEvents.CountAsync(), Is.EqualTo(valid ? 1 : 0));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task BadSignatureOrMalformedJsonDoesNotPublish(bool signedMalformed)
    {
        using var factory = new PaymentApiWebApplicationFactory();
        using var client = factory.CreateClient();
        using var request = Signed("{");
        if (!signedMalformed) request.Headers.Remove("X-Signature");
        var response = await client.SendAsync(request);
        Assert.That(response.StatusCode, Is.EqualTo(signedMalformed ? HttpStatusCode.BadRequest : HttpStatusCode.Unauthorized));
        Assert.That(factory.PublishedMessages.Count, Is.Zero);
    }

    [Test]
    public async Task ReplayIsStoredOnceAndConflictingReplayIsRejected()
    {
        using var factory = new PaymentApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var eventId = Guid.NewGuid();
        var bookingId = await CreateIntent(client);
        var body = $"{{\"eventId\":\"{eventId}\",\"bookingId\":\"{bookingId}\",\"status\":\"succeeded\"}}";
        using var first = Signed(body);
        using var replay = Signed(body);
        using var changed = Signed(body.Replace("succeeded", "failed"));
        Assert.That((await client.SendAsync(first)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await client.SendAsync(replay)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await client.SendAsync(changed)).StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        using var secondEvent = Signed(body.Replace(eventId.ToString(), Guid.NewGuid().ToString()));
        using var conflictingEvent = Signed(body.Replace(eventId.ToString(), Guid.NewGuid().ToString()).Replace("succeeded", "failed"));
        Assert.That((await client.SendAsync(secondEvent)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await client.SendAsync(conflictingEvent)).StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentDbContext>();
        Assert.That(await db.WebhookEvents.CountAsync(), Is.EqualTo(1));
        Assert.That((await db.PaymentIntents.SingleAsync()).Status, Is.EqualTo("succeeded"));
    }

    [Test]
    public async Task LegacyOutboxPreventsASecondOutcomeWithANewEventId()
    {
        using var factory = new PaymentApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var bookingId = await CreateIntent(client);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PaymentDbContext>();
        db.WebhookEvents.Add(new WebhookEvent
        {
            EventId = "legacy", BookingId = bookingId, Status = "Succeeded",
            CreatedAt = DateTime.UtcNow, MessageId = Guid.NewGuid()
        });
        await db.SaveChangesAsync();
        foreach (var status in new[] { "failed", "succeeded" })
        {
            using var request = Signed(System.Text.Json.JsonSerializer.Serialize(new { eventId = Guid.NewGuid(), bookingId, status }));
            Assert.That((await client.SendAsync(request)).StatusCode,
                Is.EqualTo(status == "failed" ? HttpStatusCode.Conflict : HttpStatusCode.OK));
        }
        Assert.That(await db.WebhookEvents.CountAsync(), Is.EqualTo(1));
        Assert.That((await db.PaymentIntents.AsNoTracking().SingleAsync()).Status, Is.EqualTo("created"));
    }

    [Test]
    public async Task OutboxRetriesAfterBrokerFailure()
    {
        using var factory = new PaymentApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var body = $"{{\"eventId\":\"{Guid.NewGuid()}\",\"bookingId\":\"{await CreateIntent(client)}\",\"status\":\"succeeded\"}}";
        using var request = Signed(body);
        Assert.That((await client.SendAsync(request)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        factory.PublishEndpointMock.SetupSequence(x => x.Publish(It.IsAny<PaymentStatusChanged>(), It.IsAny<IPipe<PublishContext<PaymentStatusChanged>>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("broker unavailable")).Returns(Task.CompletedTask);
        var worker = new WebhookOutboxWorker(factory.Services.GetRequiredService<IServiceScopeFactory>(), NullLogger<WebhookOutboxWorker>.Instance);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(8);
            bool sent = false;
            while (DateTime.UtcNow < deadline && !sent)
            {
                await Task.Delay(100);
                using var scope = factory.Services.CreateScope();
                sent = await scope.ServiceProvider.GetRequiredService<PaymentDbContext>().WebhookEvents.AnyAsync(x => x.PublishedAt != null);
            }
            Assert.That(sent, Is.True);
            factory.PublishEndpointMock.Verify(x => x.Publish(It.IsAny<PaymentStatusChanged>(), It.IsAny<IPipe<PublishContext<PaymentStatusChanged>>>(), It.IsAny<CancellationToken>()), Times.AtLeast(2));
        }
        finally { await worker.StopAsync(CancellationToken.None); worker.Dispose(); }
    }

    private static HttpRequestMessage Signed(string body)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var request = new HttpRequestMessage(HttpMethod.Post, "/payment/webhook") { Content = new ByteArrayContent(bytes) };
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        request.Headers.Add("X-Signature", Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes("test-webhook-secret"), bytes)));
        return request;
    }
}
