using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Bookings.Contracts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NotificationService.Controllers;
using NotificationService.Hubs;
using Npgsql;
using NUnit.Framework;

namespace NotificationService.Tests;

// Exercise the real HTTP middleware, routing, model binding and PostgreSQL inbox.
// Only the HTTP response from auth-service is simulated. No live tokens are used.
[NonParallelizable]
public sealed class NotificationHttpTests
{
    private const string Preferences = "/api/notifications/preferences";
    private const string Legacy = "/api/booking/notifications";
    private const string History = "/api/notifications/history";
    private const string Negotiate = "/hubs/booking/negotiate?negotiateVersion=1";
    private Guid owner;
    private Guid stranger;
    private readonly string applicationName = $"notification-http-{Guid.NewGuid():N}";
    private WebApplicationFactory<BookingNotificationsController> server = null!;

    [SetUp]
    public void StartServer()
    {
        var connection = Environment.GetEnvironmentVariable("NOTIFICATION_TEST_POSTGRES");
        if (string.IsNullOrEmpty(connection)) Assert.Ignore("Use deploy/scripts/test-bookings.ps1");
        if (new NpgsqlConnectionStringBuilder(connection).Database != "notification_test")
            Assert.Fail("Expected an isolated notification_test database.");
        var testDb = new NpgsqlConnectionStringBuilder(connection) { ApplicationName = applicationName };
        // Isolate mail preferences and in-flight PostgreSQL notifications between tests.
        owner = Guid.NewGuid();
        stranger = Guid.NewGuid();
        server = new NotificationFactory(testDb.ConnectionString, owner, stranger);
    }

    [TearDown]
    public void StopServer() => server?.Dispose();

    [Test]
    public async Task ErasureClearsOnlyOwnerAndSuppressesRedelivery()
    {
        const string path = "/internal/guests/me";
        using var a = Client("owner");
        using var b = Client("other");
        var inbox = server.Services.GetRequiredService<BookingInbox>();
        var e = new BookingStatusChangedV1(Guid.NewGuid(), Guid.NewGuid(), owner, "Confirmed",
            new DateOnly(2030, 5, 1), new DateOnly(2030, 5, 3), DateTime.UtcNow);
        await inbox.RecordAsync(e, default);
        await inbox.RecordAsync(e with { EventId = Guid.NewGuid(), BookingId = Guid.NewGuid(), GuestId = stranger }, default);
        await inbox.SetEmailAsync(owner, false, default);
        Assert.That((await a.DeleteAsync(path)).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        a.DefaultRequestHeaders.Add("X-Confirm-Erasure", "DELETE");
        b.DefaultRequestHeaders.Add("X-Confirm-Erasure", "DELETE");
        Assert.That((await a.DeleteAsync($"{path}?guestId={stranger}")).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That((await b.DeleteAsync(path)).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        for (var i = 0; i < 2; i++)
            Assert.That((await a.DeleteAsync(path)).StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        await inbox.RecordAsync(e, default);
        await inbox.SetEmailAsync(owner, false, default);
        Assert.That(await inbox.EmailEnabledAsync(owner, default), Is.True);
        Assert.That(await inbox.ExportAsync(owner, default), Is.Empty);
        Assert.That(await inbox.ExportAsync(stranger, default), Has.Count.EqualTo(1));
        await using var cmd = server.Services.GetRequiredService<NpgsqlDataSource>()
            .CreateCommand("SELECT count(*) FROM email_outbox WHERE notice_id=$1");
        cmd.Parameters.AddWithValue(e.EventId);
        Assert.That(await cmd.ExecuteScalarAsync(), Is.EqualTo(0));
    }

    [Test]
    public async Task HistoryAndReceiptsStayPrivateAcrossBothRouteVersions()
    {
        using var a = Client("owner");
        using var b = Client("other");
        var inbox = server.Services.GetRequiredService<BookingInbox>();
        var e = new BookingStatusChangedV1(Guid.NewGuid(), Guid.NewGuid(), owner, "Confirmed",
            new DateOnly(2030, 5, 1), new DateOnly(2030, 5, 3), DateTime.UtcNow);
        await inbox.RecordAsync(e, default);
        foreach (var path in new[] { Legacy, History })
        {
            var own = await a.GetFromJsonAsync<BookingNotice[]>(path);
            Assert.That(own!.Single().Id, Is.EqualTo(e.EventId));
            var foreign = await b.GetFromJsonAsync<BookingNotice[]>($"{path}?guestId={owner}");
            Assert.That(foreign, Is.Empty);
        }
        foreach (var path in new[] { Legacy, "/api/notifications" })
            Assert.That((await b.PostAsync($"{path}/{e.EventId}/read", null)).StatusCode,
                Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That((await inbox.RecentAsync(owner, default)).Single().ReadAt, Is.Null);
        Assert.That((await a.PostAsync($"/api/notifications/{e.EventId}/read", null)).StatusCode,
            Is.EqualTo(HttpStatusCode.NoContent));
        var seen = (await a.GetFromJsonAsync<BookingNotice[]>(Legacy))!.Single().ReadAt;
        Assert.That(seen, Is.Not.Null);
        Assert.That((await a.PostAsync($"{Legacy}/{e.EventId}/read", null)).StatusCode,
            Is.EqualTo(HttpStatusCode.NoContent));
        Assert.That((await a.GetFromJsonAsync<BookingNotice[]>(History))!.Single().ReadAt, Is.EqualTo(seen));
    }

    [Test]
    public async Task ExportContainsAllPersonalEventsAndPreferencesOnly()
    {
        using var a = Client("owner");
        using var b = Client("other");
        var inbox = server.Services.GetRequiredService<BookingInbox>();
        await inbox.SetEmailAsync(owner, false, default);
        for (var i = 0; i < 33; i++)
            await inbox.RecordAsync(new BookingStatusChangedV1(Guid.NewGuid(), Guid.NewGuid(), owner,
                i == 0 ? "Created" : "Confirmed", new DateOnly(2031, 2, 1), new DateOnly(2031, 2, 3),
                DateTime.UtcNow), default);
        const string path = "/internal/guests/me/notifications";
        var own = await a.GetFromJsonAsync<JsonElement>(path);
        Assert.That(own.GetProperty("owner").GetGuid(), Is.EqualTo(owner));
        Assert.That(own.GetProperty("emailEnabled").GetBoolean(), Is.False);
        Assert.That(own.GetProperty("notifications").GetArrayLength(), Is.EqualTo(33));
        Assert.That(await inbox.RecentAsync(owner, default), Has.Count.EqualTo(30));
        var other = await b.GetFromJsonAsync<JsonElement>($"{path}?guestId={owner}");
        Assert.That(other.GetProperty("notifications").GetArrayLength(), Is.Zero);
    }

    [Test]
    public async Task CommittedNotificationIsSentOnlyToOwnerSocket()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var ct = deadline.Token;
        var db = server.Services.GetRequiredService<NpgsqlDataSource>();
        await using var ready = db.CreateCommand("""
            SELECT EXISTS (SELECT FROM pg_stat_activity WHERE application_name=$1
                           AND state='idle' AND query='LISTEN booking_inbox')
            """);
        ready.Parameters.AddWithValue(applicationName);
        while (!Equals(await ready.ExecuteScalarAsync(ct), true)) await Task.Delay(20, ct);

        using var a = await OpenHubAsync("owner", ct);
        using var b = await OpenHubAsync("other", ct);
        var hub = server.Services.GetRequiredService<IHubContext<BookingHub>>();
        await server.Services.GetRequiredService<BookingInbox>().RecordAsync(
            new BookingStatusChangedV1(Guid.NewGuid(), Guid.NewGuid(), owner, "Expired",
                new DateOnly(2030, 6, 1), new DateOnly(2030, 6, 2), DateTime.UtcNow), ct);
        var notice = await ReadFrameAsync(a, ct);
        Assert.That(notice.GetProperty("target").GetString(), Is.EqualTo("BookingInboxChanged"));
        Assert.That(notice.GetProperty("arguments").GetArrayLength(), Is.Zero);
        // The next frame for the other guest must be this test marker. A broadcast
        // would have queued the notification first, even without any message body.
        await hub.Clients.User(stranger.ToString()).SendAsync("TestMarker", ct);
        var marker = await ReadFrameAsync(b, ct);
        Assert.That(marker.GetProperty("target").GetString(), Is.EqualTo("TestMarker"));
    }

    private async Task<WebSocket> OpenHubAsync(string token, CancellationToken ct)
    {
        var socket = await server.Server.CreateWebSocketClient().ConnectAsync(
            new Uri($"ws://localhost/hubs/booking?access_token={token}"), ct);
        var hello = Encoding.UTF8.GetBytes("{\"protocol\":\"json\",\"version\":1}\u001e");
        await socket.SendAsync(hello.AsMemory(), WebSocketMessageType.Text, true, ct);
        Assert.That((await ReadFrameAsync(socket, ct)).GetRawText(), Is.EqualTo("{}"));
        return socket;
    }

    private static async Task<JsonElement> ReadFrameAsync(WebSocket socket, CancellationToken ct)
    {
        var frame = new byte[2048];
        var offset = 0;
        while (offset < frame.Length)
        {
            var packet = await socket.ReceiveAsync(frame.AsMemory(offset), ct);
            Assert.That(packet.MessageType, Is.EqualTo(WebSocketMessageType.Text));
            offset += packet.Count;
            var separator = Array.IndexOf(frame, (byte)0x1e, 0, offset);
            if (separator >= 0) return JsonSerializer.Deserialize<JsonElement>(frame.AsSpan(0, separator));
        }
        throw new InvalidDataException("Unexpectedly large SignalR test frame.");
    }

    [Test]
    public async Task SettingsUseValidatedIdentityAndRequireExplicitChoice()
    {
        using var a = Client("owner");
        using var b = Client("other");
        Assert.That((await a.PutAsJsonAsync(Preferences, new { })).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That((await a.PutAsJsonAsync(Preferences, new { emailEnabled = false, guestId = stranger })).StatusCode,
            Is.EqualTo(HttpStatusCode.NoContent));
        Assert.That((await a.GetFromJsonAsync<BookingNotificationsController.Preferences>(Preferences))!.EmailEnabled, Is.False);
        Assert.That((await b.GetFromJsonAsync<BookingNotificationsController.Preferences>(Preferences))!.EmailEnabled, Is.True);
    }

    [TestCase(null)]
    [TestCase("rejected")]
    [TestCase("expired")]
    [TestCase("empty-subject")]
    public async Task HistoryPreferencesAndHubRequireAValidSession(string? token)
    {
        using var client = Client(token);
        Assert.That((await client.GetAsync(History)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That((await client.GetAsync(Preferences)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That((await client.PostAsync(Negotiate, null)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task OnlyAdminCanReadAggregateMailMetrics()
    {
        const string url = "/api/notifications/metrics";
        using var anonymous = Client(null);
        using var guest = Client("owner");
        using var admin = Client("other");
        guest.DefaultRequestHeaders.Add("X-Role", "admin");
        Assert.That((await anonymous.GetAsync(url)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That((await guest.GetAsync(url)).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        async Task<Dictionary<string, long>> ReadMetrics()
        {
            using var response = await admin.GetAsync(url);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.Content.Headers.ContentType!.MediaType, Is.EqualTo("text/plain"));
            var text = await response.Content.ReadAsStringAsync();
            Assert.That(text, Does.Not.Contain(owner.ToString()).And.Not.Contain("PMS-secret"));
            return text.Split('\n').Where(line => line.StartsWith("notification_email_"))
                .Select(line => line.Split(' ')).ToDictionary(pair => pair[0], pair => long.Parse(pair[1]));
        }
        var before = await ReadMetrics();
        var e = new BookingStatusChangedV1(Guid.NewGuid(), Guid.NewGuid(), owner, "Confirmed",
            new DateOnly(2030, 6, 1), new DateOnly(2030, 6, 2), DateTime.UtcNow, "PMS-secret");
        await server.Services.GetRequiredService<BookingInbox>().RecordAsync(e, default);
        var pending = await ReadMetrics();
        Assert.That(pending["notification_email_pending"], Is.EqualTo(before["notification_email_pending"] + 1));
        var db = server.Services.GetRequiredService<NpgsqlDataSource>();
        await using var sent = db.CreateCommand("UPDATE email_outbox SET attempts=2, sent_at=now() WHERE notice_id=$1");
        sent.Parameters.AddWithValue(e.EventId);
        await sent.ExecuteNonQueryAsync();
        var after = await ReadMetrics();
        foreach (var (key, value) in new[] { ("attempts_total", 2), ("accepted_total", 1), ("errors_total", 1),
                     ("failed_total", 0), ("skipped_total", 0), ("pending", 0) })
            Assert.That(after["notification_email_" + key] - before["notification_email_" + key], Is.EqualTo(value));
        await server.Services.GetRequiredService<BookingInbox>().EraseAsync(owner, default);
        Assert.That(await ReadMetrics(), Is.EquivalentTo(after));
    }

    [Test]
    public async Task QueryTokenOnlyAppliesToSignalR()
    {
        using var client = Client(null);
        Assert.That((await client.GetAsync(History + "?access_token=owner")).StatusCode,
            Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That((await client.PostAsync(Negotiate + "&access_token=owner", null)).StatusCode,
            Is.EqualTo(HttpStatusCode.OK));
    }

    private HttpClient Client(string? token)
    {
        var client = server.CreateClient();
        if (token != null) client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        return client;
    }

    private sealed class NotificationFactory(string connection, Guid owner, Guid other)
        : WebApplicationFactory<BookingNotificationsController>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("ConnectionStrings:Postgres", connection);
            builder.UseSetting("Mailpit:Enabled", "false");
            // Health check registration constructs the bus even when hosting is disabled.
            builder.UseSetting("RabbitMq:Password", Guid.NewGuid().ToString("N"));
            builder.ConfigureServices(services =>
            {
                // No external broker is needed for these HTTP requests.
                foreach (var item in services.Where(s => s.ServiceType == typeof(IHostedService)
                    && s.ImplementationType?.Namespace?.StartsWith("MassTransit") == true).ToArray())
                    services.Remove(item);
                services.AddHttpClient("auth").ConfigurePrimaryHttpMessageHandler(() => new AuthResponse(owner, other));
            });
        }
    }

    private sealed class AuthResponse(Guid owner, Guid other) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.That(request.RequestUri?.AbsoluteUri, Is.EqualTo("http://auth-service:8080/validate-token"));
            var token = request.Headers.Authorization?.Parameter;
            if (token is not ("owner" or "other" or "expired" or "empty-subject"))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            var sub = token switch { "other" => other, "empty-subject" => Guid.Empty, _ => owner };
            var exp = DateTimeOffset.UtcNow.AddMinutes(token == "expired" ? -1 : 5).ToUnixTimeSeconds();
            var claims = new { sub, exp, role = token == "other" ? "admin" : "guest" };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { claims }) });
        }
    }
}
