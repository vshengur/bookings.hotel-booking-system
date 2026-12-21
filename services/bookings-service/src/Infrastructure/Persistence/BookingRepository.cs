using BookingService.Application.Interfaces;
using BookingService.Application.DTOs;
using BookingService.Domain.Aggregates.Booking;

using Microsoft.EntityFrameworkCore;

using Polly;
using Polly.Retry;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BookingService.Infrastructure.Persistence
{
    public class BookingRepository : IBookingRepository
    {
        private readonly BookingDbContext _context;
        private readonly AsyncRetryPolicy _retryPolicy;

        public BookingRepository(BookingDbContext context)
        {
            _context = context;
            _retryPolicy = Policy
                .Handle<DbUpdateException>()
                .WaitAndRetryAsync(3,
                    attempt => TimeSpan.FromMilliseconds(200 * attempt));
        }

        public async Task AddAsync(Booking booking, CancellationToken ct = default)
        {
            await _retryPolicy.ExecuteAsync(() =>
                _context.Bookings.AddAsync(booking, ct).AsTask());
        }

        public Task<Booking?> GetAsync(Guid id, CancellationToken ct = default) =>
            _context.Bookings
                .Include(b => b.Items)
                .FirstOrDefaultAsync(b => b.Id == id, ct);

        public async Task<IReadOnlyList<Booking>> GetByGuestAsync(
            Guid guestId, int page, int pageSize, CancellationToken ct = default)
        {
            var list = await _context.Bookings
                .AsNoTracking()
                .Include(b => b.Items)
                .Where(b => b.GuestId == guestId)
                .OrderByDescending(b => b.CreatedAtUtc)
                .ThenByDescending(b => b.Id)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync(ct);
            return list;
        }
        
        public async Task<GuestHistory> GetHistoryAsync(
            Guid guestId, DateOnly today, int page, int pageSize, CancellationToken ct)
        {
            // A cancellation or new booking between queries must not skew the page and totals.
            await using var snapshot = await _context.Database.BeginTransactionAsync(
                System.Data.IsolationLevel.RepeatableRead, ct);
            var owned = _context.Bookings.Where(b => b.GuestId == guestId);
            var counts = await owned.GroupBy(b => b.GuestId)
                .Select(g => new {
                    Total = g.Count(),
                    Confirmed = g.Count(b => b.Status == BookingStatus.Confirmed),
                    Past = g.Count(b => b.Status == BookingStatus.Confirmed && b.CheckOutDate <= today)
                }).SingleOrDefaultAsync(ct);
            var totals = await owned.Where(b => b.Status == BookingStatus.Confirmed)
                .SelectMany(b => b.Items)
                .GroupBy(i => i.PricePerNight.Currency.ToUpper())
                .OrderBy(g => g.Key)
                .Select(g => new CurrencyTotal(g.Key, g.Sum(i => i.QuotedTotal ?? i.PricePerNight.Amount * i.Nights)))
                .ToListAsync(ct);
            var ids = await owned.Select(b => b.Id).ToArrayAsync(ct);
            var bookings = await GetByGuestAsync(guestId, page, pageSize, ct);
            await snapshot.CommitAsync(ct);
            return new GuestHistory(bookings, new BookingSummary(
                counts?.Total ?? 0, counts?.Confirmed ?? 0, counts?.Past ?? 0, totals), ids);
        }

        public async Task<int> GetOccupancyPercentAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
        {
            // ⚠️  Заглушка: в реальном проекте нужно брать «кол-во занятых комнат / общее число комнат».
            // Пока просто считаем кол-во бронирований в нужном диапазоне
            var total = await _context.Bookings.CountAsync(ct);
            if (total == 0) return 0;

            var overlapped = await _context.Bookings
                .CountAsync(b =>
                      b.CheckInDate < to &&
                      b.CheckOutDate > from, ct);

            return (int)Math.Round((double)overlapped * 100 / total);
        }

        public Task UpsertAsync(Booking booking, CancellationToken ct = default(CancellationToken))
        {
            _context.Bookings.Update(booking);
            return Task.CompletedTask;
        }
    }
}
