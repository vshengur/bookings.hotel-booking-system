using System;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using NotificationService;
using Microsoft.AspNetCore.Mvc;

namespace NotificationService.Controllers;

[ApiController]
[Route("api/booking/notifications")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class BookingNotificationsController(BookingInbox inbox) : ControllerBase
{
    // This inbox is personal, including for administrators.
    private bool TryOwner(out Guid owner) =>
        Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out owner) && owner != Guid.Empty;

    public sealed record Preferences([property: System.Text.Json.Serialization.JsonRequired] bool EmailEnabled);

    [HttpGet("/api/notifications/preferences")]
    public async Task<IActionResult> GetPreferences(CancellationToken ct)
    {
        if (!TryOwner(out var owner)) return Unauthorized();
        return Ok(new Preferences(await inbox.EmailEnabledAsync(owner, ct)));
    }

    [HttpPut("/api/notifications/preferences")]
    public async Task<IActionResult> UpdatePreferences(Preferences settings, CancellationToken ct)
    {
        if (!TryOwner(out var owner)) return Unauthorized();
        await inbox.SetEmailAsync(owner, settings.EmailEnabled, ct);
        return NoContent();
    }

    [HttpGet("/internal/guests/me/notifications")]
    public async Task<IActionResult> Export(CancellationToken ct)
    {
        if (!TryOwner(out var owner)) return Unauthorized();
        return Ok(new {
            Owner = owner,
            EmailEnabled = await inbox.EmailEnabledAsync(owner, ct),
            Notifications = await inbox.ExportAsync(owner, ct)
        });
    }

    [HttpGet("/api/notifications/history")]
    [HttpGet]
    public async Task<IActionResult> Recent(CancellationToken ct)
    {
        if (!TryOwner(out var owner)) return Unauthorized();
        return Ok(await inbox.RecentAsync(owner, ct));
    }

    [HttpPost("/api/notifications/{id:guid}/read")]
    [HttpPost("{id:guid}/read")]
    public async Task<IActionResult> MarkRead(Guid id, CancellationToken ct)
    {
        if (!TryOwner(out var owner)) return Unauthorized();
        return await inbox.MarkReadAsync(owner, id, ct) ? NoContent() : NotFound();
    }
}
