using System;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using BookingService.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;

namespace BookingService.Api.Controllers;

[ApiController]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class GuestErasureController(GuestErasure erasure) : ControllerBase
{
    [HttpGet("/internal/guests/me/closure")]
    public async Task<IActionResult> Status(CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var owner) || owner == Guid.Empty)
            return Unauthorized();
        if (User.FindFirstValue(ClaimTypes.Role) is not ("" or "guest")) return StatusCode(403);
        if (Request.QueryString.HasValue) return BadRequest();
        return Ok(new { closed = await erasure.IsClosedAsync(owner, ct) });
    }

    [HttpDelete("/internal/guests/me")]
    public async Task<IActionResult> Close(CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var owner) || owner == Guid.Empty)
            return Unauthorized();
        if (User.FindFirstValue(ClaimTypes.Role) is not ("" or "guest")) return StatusCode(403);
        if (Request.QueryString.HasValue || Request.Headers["X-Confirm-Erasure"] != "DELETE") return BadRequest();
        return await erasure.CloseAsync(owner, DateOnly.FromDateTime(DateTime.UtcNow), ct) switch
        {
            ClosureResult.Complete => NoContent(),
            ClosureResult.ActiveBooking => Conflict(new { code = "active_booking" }),
            ClosureResult.UnsettledPayment => Conflict(new { code = "unsettled_payment" }),
            _ => StatusCode(503)
        };
    }
}
