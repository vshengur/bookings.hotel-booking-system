using System;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using BookingService.Infrastructure.Adapters;
using BookingService.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;

namespace BookingService.Api.Controllers;

[ApiController]
[Route("api/bookings/properties/{propertyId:long}/stays")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class PropertyStaysController(PropertyDirectory directory, StayRegister register) : ControllerBase
{
    private bool IsStaff => User.IsInRole("manager") || User.IsInRole("admin");

    [HttpGet]
    public async Task<IActionResult> List(long propertyId, [FromQuery] DateOnly start, [FromQuery] DateOnly end,
        CancellationToken ct, [FromQuery] int page = 1)
    {
        if (!IsStaff) return StatusCode(403);
        if (propertyId <= 0 || start == default || end.DayNumber - start.DayNumber is < 1 or > 31 ||
            page < 1 || (long)(page - 1) * StayRegister.PageSize > int.MaxValue) return BadRequest();
        var scope = await directory.ResolveAsync(propertyId, Request.Headers.Authorization.ToString(), ct);
        if (scope.Status != 200) return StatusCode(scope.Status);
        return Ok(await register.ReadAsync(scope.Rooms, start, end, page, ct));
    }

    [HttpPost("{id:guid}/{operation}")]
    public async Task<IActionResult> Register(long propertyId, Guid id, string operation, CancellationToken ct)
    {
        if (!IsStaff || !Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var staff))
            return StatusCode(403);
        if (propertyId <= 0 || id == Guid.Empty || operation is not ("check-in" or "check-out")) return BadRequest();
        var scope = await directory.ResolveAsync(propertyId, Request.Headers.Authorization.ToString(), ct);
        if (scope.Status != 200) return StatusCode(scope.Status);
        await register.RegisterAsync(scope.Rooms.Keys.ToArray(), id, operation == "check-in", staff, ct);
        return NoContent();
    }
}
