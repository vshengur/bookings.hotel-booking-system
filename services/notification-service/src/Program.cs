using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Bookings.Contracts;
using MassTransit;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using NotificationService;
using NotificationService.Hubs;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
// SignalR clients may use access_token in the query string.
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
var config = builder.Configuration;
var connection = config.GetConnectionString("Postgres") ?? new NpgsqlConnectionStringBuilder
{
    Host = "notification-db", Database = "notifications", Username = "postgres",
    Password = config["DB_PASSWORD"] ?? throw new InvalidOperationException("Missing notification DB password")
}.ConnectionString;
builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(connection));
builder.Services.AddSingleton<BookingInbox>();
builder.Services.AddHostedService<BookingInboxListener>();
if (config.GetValue<bool>("Mailpit:Enabled"))
{
    var key = config["GUEST_SERVICE_KEY"];
    if (key is null)
        builder.Services.AddSingleton(new GuestDirectory(null, null)); // Standalone recovery tests and chart 0.3
    else
    {
        if (key.Length < 32) throw new InvalidOperationException("Guest service key is too short.");
        builder.Services.AddSingleton(_ => Grpc.Net.Client.GrpcChannel.ForAddress("http://guest-service:9090"));
        builder.Services.AddSingleton(sp => new GuestDirectory(
            new Guest.V1.GuestService.GuestServiceClient(sp.GetRequiredService<Grpc.Net.Client.GrpcChannel>()), key));
    }
    builder.Services.AddHostedService<MailpitDelivery>();
}
builder.Services.AddHttpClient("auth", client => client.Timeout = TimeSpan.FromSeconds(5))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddControllers();
builder.Services.AddSignalR();
builder.Services.AddMassTransit(x =>
{
    x.AddConsumer<BookingStatusConsumer>();
    x.UsingRabbitMq((context, bus) =>
    {
        bus.Host("rabbitmq", "/", h =>
        {
            h.Username(config["RabbitMq:Username"] ?? "booking");
            h.Password(config["RabbitMq:Password"] ?? throw new InvalidOperationException("Missing RabbitMQ password"));
        });
        bus.ReceiveEndpoint(BookingStatusChangedV1.Queue, endpoint =>
        {
            // The publisher binds the status exchange to this same durable queue.
            endpoint.ConfigureConsumeTopology = false;
            endpoint.UseMessageRetry(r => r.Intervals(1000, 2000, 5000, 10000, 30000));
            endpoint.ConfigureConsumer<BookingStatusConsumer>(context);
        });
    });
});
builder.Services.AddHealthChecks().AddCheck<DatabaseHealth>("notifications-db");

var app = builder.Build();
await app.Services.GetRequiredService<BookingInbox>().InitializeAsync(app.Lifetime.ApplicationStopping);
app.UseRouting();
app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path == "/health") { await next(); return; }
    var bearer = ctx.Request.Headers.Authorization.ToString();
    if (ctx.Request.Path.StartsWithSegments("/hubs/booking") &&
        ctx.Request.Query["access_token"] is { Count: 1 } query)
        bearer = "Bearer " + query;
    if (!bearer.StartsWith("Bearer ", StringComparison.Ordinal))
    { ctx.Response.StatusCode = 401; return; }

    using var request = new HttpRequestMessage(HttpMethod.Get, "http://auth-service:8080/validate-token");
    request.Headers.TryAddWithoutValidation("Authorization", bearer);
    var client = ctx.RequestServices.GetRequiredService<IHttpClientFactory>().CreateClient("auth");
    using var response = await client.SendAsync(request, ctx.RequestAborted);
    if (response.StatusCode != HttpStatusCode.OK) { ctx.Response.StatusCode = 401; return; }
    using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ctx.RequestAborted),
        cancellationToken: ctx.RequestAborted);
    if (!json.RootElement.TryGetProperty("claims", out var claims) ||
        !claims.TryGetProperty("sub", out var sub) || !Guid.TryParse(sub.GetString(), out var owner) ||
        owner == Guid.Empty || !claims.TryGetProperty("exp", out var exp) || !exp.TryGetInt64(out var expiry)
        || expiry <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
    { ctx.Response.StatusCode = 401; return; }
    var identity = new ClaimsIdentity(new[] {
        new Claim(ClaimTypes.NameIdentifier, owner.ToString()), new Claim("exp", exp.GetRawText())
    }, "auth-service");
    if (claims.TryGetProperty("role", out var role) && role.ValueKind == JsonValueKind.String &&
        role.GetString() == "admin")
        identity.AddClaim(new Claim(ClaimTypes.Role, "admin"));
    ctx.User = new ClaimsPrincipal(identity);
    await next();
});
app.MapHealthChecks("/health");
app.MapControllers();
app.MapHub<BookingHub>("/hubs/booking");
app.Run();

sealed class DatabaseHealth(NpgsqlDataSource db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("SELECT 1 FROM booking_notifications LIMIT 1");
        await cmd.ExecuteNonQueryAsync(ct);
        return HealthCheckResult.Healthy();
    }
}
