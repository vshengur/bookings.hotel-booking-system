using AutoMapper;

using Bookings.Common.ValueObjects;
using Bookings.Guests;

using BookingService.Application.Commands;
using BookingService.Application.Abstractions;
using BookingService.Application.DTOs;
using BookingService.Application.Interfaces;
using BookingService.Domain.Aggregates.Booking;

using MediatR;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace BookingService.Api.Controllers
{
    public record MoneyDto(decimal Amount, string Currency = "EUR");
    public record BookingLineItemDto(long RoomId, int Adults, int Children, int Nights, MoneyDto PricePerNight, decimal[]? NightlyAmounts = null);
    public record CreateBookingRequest(Guid BookingId, Guid GuestId, DateOnly CheckIn, DateOnly CheckOut, List<BookingLineItemDto> Items, string? PromoCode);
    public record CancelBookingRequest(string? Reason);

    [ApiController]
    [Route("api/[controller]")]
    public class BookingController : ControllerBase
    {
        private readonly IBookingRepository _repo;
        private readonly IMapper _mapper;
        private readonly ISender _sender;
        private readonly IGuestDirectory _guests;
        private readonly IGuestSpending _spending;

        public BookingController(
            IBookingRepository repo,
            ISender sender,
            IMapper mapper,
            IGuestDirectory guests,
            IGuestSpending spending)
        {
            _repo = repo;
            _sender = sender;
            _mapper = mapper;
            _guests = guests;
            _spending = spending;
        }

        private bool CanAccess(Guid owner) => User.IsInRole("admin") ||
            (Guid.TryParse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var id) && id == owner);

        [HttpPost]
        public async Task<IResult> Create([FromBody] CreateBookingRequest req)
        {
            if (!CanAccess(req.GuestId)) return Results.StatusCode(403);
            var id = req.BookingId == Guid.Empty ? Guid.NewGuid() : req.BookingId;
            var items = req.Items?.Select(i => i is null ? null! : new CreateBookingItem(
                i.RoomId, i.Adults, i.Children, i.Nights,
                i.PricePerNight is null ? null! : new Money(i.PricePerNight.Amount, i.PricePerNight.Currency),
                i.NightlyAmounts)).ToList()!;

            await _sender.Send(new CreateBookingCommand(
                id, req.GuestId, req.CheckIn, req.CheckOut, items, req.PromoCode));

            return Results.Accepted($"/bookings/{id}", new { bookingId = id });
        }

        [HttpGet]
        [Route("/api/bookings")]
        public async Task<ActionResult<BookingDto[]>> GetByGuest(
            [FromQuery] Guid guestId,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 20)
        {
            if (guestId == Guid.Empty)
                return BadRequest("guestId is required");

            if (!CanAccess(guestId)) return StatusCode(403);
            if (!ValidPage(page, pageSize)) return BadRequest("Invalid page or pageSize");
            var bookings = await _repo.GetByGuestAsync(guestId, page, pageSize, HttpContext.RequestAborted);
            return Ok(bookings.Select(b => _mapper.Map<BookingDto>(b)));
        }

        [HttpGet("/internal/guests/me/bookings")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public async Task<IActionResult> Export()
        {
            if (!Guid.TryParse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var owner)
                || owner == Guid.Empty) return Unauthorized();

            var ct = HttpContext.RequestAborted;
            var bookings = await _repo.GetByGuestAsync(owner, 1, int.MaxValue, ct);
            if (bookings.Any(b => b.GuestId != owner)) return StatusCode(503);
            var payments = await _spending.GetPaymentsAsync(bookings.Select(b => b.Id).ToArray(), ct);
            if (payments == null) return StatusCode(503);

            return Ok(new {
                Owner = owner,
                Bookings = bookings.Select(b => new {
                    b.Id, b.CheckInDate, b.CheckOutDate, b.Status, b.CreatedAtUtc, b.HoldMinutes,
                    b.ConfirmedAtUtc, b.CancelledAtUtc,
                    Items = b.Items.Select(i => new {
                        i.RoomId, i.Adults, i.Children, i.Nights,
                        NightlyAmount = i.PricePerNight.Amount, i.PricePerNight.Currency, i.NightlyAmounts, i.SubtotalAmount
                    })
                }),
                Payments = payments
            });
        }

        [HttpGet("/api/bookings/history")]
        public async Task<ActionResult<BookingHistoryDto>> History(
            [FromQuery] Guid guestId, [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
        {
            if (guestId == Guid.Empty) return BadRequest("guestId is required");
            if (!CanAccess(guestId)) return StatusCode(403);
            if (!ValidPage(page, pageSize)) return BadRequest("Invalid page or pageSize");

            var result = await _repo.GetHistoryAsync(guestId, DateOnly.FromDateTime(DateTime.UtcNow),
                page, pageSize, HttpContext.RequestAborted);
            var spent = await _spending.GetSpentAsync(result.BookingIds, HttpContext.RequestAborted);
            return Ok(new BookingHistoryDto(result.Bookings.Select(b => _mapper.Map<BookingDto>(b)).ToArray(),
                result.Summary with { TotalSpent = spent }, page, pageSize));
        }

        private static bool ValidPage(int page, int size) =>
            page > 0 && size is >= 1 and <= 100 && (long)(page - 1) * size <= int.MaxValue;

        [HttpGet("{id}")]
        public async Task<ActionResult<BookingDto>> Get(Guid id, [FromQuery] bool includeContact = false)
        {
            var booking = await _repo.GetAsync(id, HttpContext.RequestAborted);
            if (booking is null || !CanAccess(booking.GuestId)) return NotFound();
            var dto = _mapper.Map<BookingDto>(booking);
            if (includeContact)
                dto = dto with { GuestContact = await _guests.LookupAsync(booking.GuestId, HttpContext.RequestAborted) };
            return Ok(dto);
        }

        [HttpPost("{id}/confirm")]
        public async Task<IActionResult> Confirm(Guid id)
        {
            if (id == Guid.Empty) return BadRequest("Booking id required");
            var booking = await _repo.GetAsync(id);
            if (!User.IsInRole("admin")) return StatusCode(403);
            if (booking is null)
                return NotFound();

            await _sender.Send(new ConfirmBookingCommand(id));
            return NoContent();
        }

        [HttpPost("{id}/cancel")]
        public async Task<IActionResult> Cancel(Guid id, [FromBody] CancelBookingRequest? request)
        {
            if (id == Guid.Empty) return BadRequest("Booking id required");
            var booking = await _repo.GetAsync(id);
            if (booking is null || !CanAccess(booking.GuestId))
                return NotFound();

            var reason = string.IsNullOrWhiteSpace(request?.Reason)
                ? "Cancelled by user"
                : request!.Reason!.Trim();

            await _sender.Send(new CancelBookingCommand(id, reason));
            return NoContent();
        }
    }
}
