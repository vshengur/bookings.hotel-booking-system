using FluentValidation;
using Bookings.Guests;

using MassTransit;

using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

using PaymentService.Application.DTOs;
using PaymentService.Application.Messages;
using PaymentService.API.Services;
using PaymentService.Infrastructure.Persistence;
using PaymentService.Infrastructure.PSPClient;

using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using PaymentService.Application.Configuration;

namespace PaymentService.API.Controllers;

[ApiController]
[Route("payment")]
public class PaymentController : ControllerBase
{
    private readonly IPaymentIntentService _paymentIntentService;
    private readonly PaymentOutcomeService _outcomes;
    private readonly IGuestDirectory _guests;
    private readonly PaymentDbContext _db;
    private readonly IPublishEndpoint _bus;
    private readonly PaymentServiceProviderClient _psp;
    private readonly IValidator<CreatePaymentIntentRequest> _validator;
    private readonly PspSettings _pspSettings;
    private readonly PaymentSettings _paymentSettings;
    private readonly IWebHostEnvironment _environment;

    public PaymentController(
        IPaymentIntentService paymentIntentService,
        PaymentDbContext db,
        IPublishEndpoint bus,
        PaymentServiceProviderClient psp,
        IValidator<CreatePaymentIntentRequest> validator, IOptions<PspSettings> pspSettings,
        IOptions<PaymentSettings> paymentSettings, IWebHostEnvironment environment, PaymentOutcomeService outcomes,
        IGuestDirectory guests)
    {
        _paymentIntentService = paymentIntentService;
        _outcomes = outcomes;
        _guests = guests;
        _db = db;
        _bus = bus;
        _psp = psp;
        _validator = validator;
        _pspSettings = pspSettings.Value;
        _paymentSettings = paymentSettings.Value;
        _environment = environment;
    }

    private bool FromBookingService()
    {
        var key = HttpContext.RequestServices.GetRequiredService<IConfiguration>()["BOOKING_SERVICE_KEY"];
        return !string.IsNullOrEmpty(key) && CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(Request.Headers["X-Service-Key"].ToString()));
    }

    // Booking resolves the owner and supplies only IDs from that guest's history.
    [HttpPost("/internal/payments/export")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Export([FromBody] Guid[] bookingIds, CancellationToken ct)
    {
        if (!FromBookingService()) return StatusCode(403);
        if (bookingIds.Length is < 1 or > 500 || bookingIds.Contains(Guid.Empty)) return BadRequest();

        return Ok(await _db.PaymentIntents.AsNoTracking()
            .Where(p => bookingIds.Contains(p.BookingId))
            .OrderBy(p => p.BookingId)
            .Select(p => new { p.BookingId, AmountMinor = p.Amount, p.Currency, p.Status, p.CreatedAt })
            .ToListAsync(ct));
    }

    [HttpPost("/internal/payments/totals")]
    public async Task<IActionResult> Totals([FromBody] Guid[] bookingIds, CancellationToken ct)
    {
        if (!FromBookingService()) return StatusCode(403);
        if (bookingIds.Length is < 1 or > 500 || bookingIds.Contains(Guid.Empty)) return BadRequest();

        var totals = await _db.PaymentIntents.AsNoTracking()
            .Where(p => bookingIds.Contains(p.BookingId) && p.Status == "succeeded")
            .GroupBy(p => p.Currency.ToUpper())
            .Select(g => new { Currency = g.Key, Minor = g.Sum(p => p.Amount) })
            .ToListAsync(ct);
        return Ok(totals.Select(t => new { t.Currency, Amount = t.Minor / 100m }));
    }

    private sealed record BookingAccess(string Status, DateTimeOffset? PaymentExpiresAt, Guid GuestId);

    private async Task<BookingAccess?> GetBookingAccess(Guid id, CancellationToken ct)
    {
        if (!Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.Ordinal)) return null;
        using var request = new HttpRequestMessage(HttpMethod.Get, $"http://bookings-service/api/booking/{id}");
        request.Headers.TryAddWithoutValidation("Authorization", Request.Headers.Authorization.ToString());
        var client = HttpContext.RequestServices.GetRequiredService<IHttpClientFactory>().CreateClient();
        using var response = await client.SendAsync(request, ct);
        return response.StatusCode == System.Net.HttpStatusCode.OK
            ? await response.Content.ReadFromJsonAsync<BookingAccess>(ct) : null;
    }

    [HttpPost("intent")]
    public async Task<IActionResult> CreateIntent(
        [FromBody] CreatePaymentIntentRequest request,
        CancellationToken ct, [FromQuery] bool includeContact = false)
    {
        // The booking saga pre-creates the intent over the internal API.
        // When the frontend calls this endpoint with just { bookingId }, return the existing intent.
        if (request.BookingId == Guid.Empty) return BadRequest("BookingId is required.");
        var internalCall = FromBookingService();
        var booking = internalCall ? null : await GetBookingAccess(request.BookingId, ct);
        if (!internalCall && booking is null) return StatusCode(403);
        var existing = await _db.PaymentIntents
            .AsNoTracking()
            .FirstOrDefaultAsync(i => i.BookingId == request.BookingId, ct);

        if (existing is not null)
        {
            // Only the authenticated booking response can identify the guest.
            var contact = includeContact && booking != null
                ? await _guests.LookupAsync(booking.GuestId, ct) : null;
            return Ok(new CreatePaymentIntentResponse(
                existing.Id, existing.BookingId, existing.Amount, existing.Currency, existing.Status, contact));
        }

        if (!internalCall) return NotFound();
        var validation = await _validator.ValidateAsync(request, ct);
        if (!validation.IsValid)
            return BadRequest(validation.Errors.Select(e => new { e.PropertyName, e.ErrorMessage }));

        var result = await _paymentIntentService.CreateIntentAsync(request, ct);
        return result.ReusedExistingIntent
            ? Ok(result.Response)
            : Accepted(result.Response);
    }

    [HttpPost("refund/{bookingId:guid}")]
    public async Task<IActionResult> Refund(Guid bookingId, CancellationToken ct)
    {
        if (!FromBookingService()) return StatusCode(403);
        var intent = await _db.PaymentIntents
            .FirstOrDefaultAsync(i => i.BookingId == bookingId, ct);

        if (intent is null)
            return NotFound();

        if (intent.Status == "refunded") return Ok(true);
        var simulated = intent.ProviderRef?.StartsWith("poc-stub-", StringComparison.Ordinal) == true;
        if (simulated)
        {
            if (!_paymentSettings.EnablePspSimulation) return Conflict();
            // A timeout may race the webhook. Only close an unpaid test intent.
            // Older test releases stored the outcome in the outbox alone.
            var closed = await _db.PaymentIntents
                .Where(x => x.BookingId == bookingId && x.Status == "created" &&
                    !_db.WebhookEvents.Any(e => e.BookingId == bookingId && e.Status == "Succeeded"))
                .ExecuteUpdateAsync(update => update.SetProperty(x => x.Status, "cancelled"), ct);
            if (closed == 1) return NoContent();
            // An API retry and a cancellation event can arrive together.
            // Only the winner of the conditional update publishes Refunded.
            var refunded = await _db.PaymentIntents
                .Where(x => x.BookingId == bookingId && (x.Status == "succeeded" ||
                    (x.Status == "created" && _db.WebhookEvents.Any(e =>
                        e.BookingId == bookingId && e.Status == "Succeeded"))))
                .ExecuteUpdateAsync(update => update.SetProperty(x => x.Status, "refunded"), ct);
            if (refunded == 0) return NoContent();
            await _bus.Publish(new PaymentStatusChanged(bookingId, "Refunded"), ct);
            return Ok(true);
        }
        if (intent.Status != "succeeded" &&
            !await _db.WebhookEvents.AnyAsync(e => e.BookingId == bookingId && e.Status == "Succeeded", ct))
            return NoContent();
        var ok = await _psp.RefundAsync(intent.Id, intent.Amount, ct);
        if (ok)
        {
            intent.Status = "refunded";
            await _db.SaveChangesAsync(ct);

            await _bus.Publish(new PaymentStatusChanged(bookingId, "Refunded"), ct);
        }

        return ok ? Ok(true) : StatusCode(StatusCodes.Status502BadGateway, "Payment provider rejected refund");
    }

    // Signature: lowercase or uppercase hex HMAC-SHA256 of the exact request bytes.
    [HttpPost("webhook")]
    [RequestSizeLimit(65536)]
    public async Task<IActionResult> Webhook([FromHeader(Name = "X-Signature")] string? sig, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_pspSettings.WebhookSecret)) return StatusCode(503);
        await using var buffer = new MemoryStream();
        await Request.Body.CopyToAsync(buffer, ct);
        var bytes = buffer.ToArray();
        byte[] signature;
        try { signature = Convert.FromHexString(sig ?? ""); }
        catch (FormatException) { return Unauthorized(); }
        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(_pspSettings.WebhookSecret), bytes);
        if (signature.Length != expected.Length || !CryptographicOperations.FixedTimeEquals(signature, expected)) return Unauthorized();
        try
        {
            using var doc = JsonDocument.Parse(bytes);
            var body = doc.RootElement;
            if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("status", out var statusProperty) || statusProperty.ValueKind != JsonValueKind.String) return BadRequest();
            if (!body.TryGetProperty("eventId", out var eventProperty) || eventProperty.ValueKind != JsonValueKind.String) return BadRequest();
            var eventId = eventProperty.GetString();
            if (string.IsNullOrWhiteSpace(eventId) || eventId.Length > 128) return BadRequest();
            var raw = statusProperty.GetString();
            if (!string.Equals(raw, "succeeded", StringComparison.OrdinalIgnoreCase) && !string.Equals(raw, "failed", StringComparison.OrdinalIgnoreCase)) return BadRequest();
            JsonElement id;
            if (!body.TryGetProperty("bookingId", out id))
            {
                if (!body.TryGetProperty("metadata", out var metadata) || metadata.ValueKind != JsonValueKind.Object || !metadata.TryGetProperty("bookingId", out id)) return BadRequest();
            }
            if (id.ValueKind != JsonValueKind.String || !Guid.TryParse(id.GetString(), out var bookingId) || bookingId == Guid.Empty) return BadRequest();
            var status = string.Equals(raw, "succeeded", StringComparison.OrdinalIgnoreCase) ? "Succeeded" : "Failed";
            return await EnqueueStatus(eventId, bookingId, status, ct);
        }
        catch (JsonException) { return BadRequest(); }
    }

    // This endpoint is available only when explicitly enabled in Development.
    [HttpPost("simulate/{bookingId:guid}")]
    public async Task<IActionResult> SimulatePayment(Guid bookingId, CancellationToken ct, [FromQuery] string scenario = "success")
    {
        if (!_environment.IsDevelopment() || !_paymentSettings.EnablePspSimulation) return NotFound();
        var booking = await GetBookingAccess(bookingId, ct);
        if (booking is null) return StatusCode(403);
        var eventId = $"poc-payment-{bookingId:N}";
        var payable = booking.Status == "AwaitingPayment" && booking.PaymentExpiresAt > DateTimeOffset.UtcNow;
        // A repeat after confirmation may acknowledge the same event, never create a new one.
        if (!payable && !await _db.WebhookEvents.AnyAsync(x => x.EventId == eventId && x.BookingId == bookingId, ct))
            return Conflict();
        if (scenario == "bank_unavailable")
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = "Could not connect to the bank. Please try again." });
        var status = scenario switch
        {
            "success" => "Succeeded",
            "insufficient_funds" or "expired_card" => "Failed",
            _ => null
        };
        if (status is null) return BadRequest(new { message = "Unknown test payment scenario." });
        return await EnqueueStatus(eventId, bookingId, status, ct);
    }

    private async Task<IActionResult> EnqueueStatus(string eventId, Guid bookingId, string status, CancellationToken ct)
    {
        return await _outcomes.RecordAsync(eventId, bookingId, status, ct) switch
        {
            OutcomeResult.Accepted => Ok(),
            OutcomeResult.NotReady => StatusCode(StatusCodes.Status503ServiceUnavailable),
            _ => Conflict()
        };
    }

}
