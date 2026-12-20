using BookingService.Domain.Aggregates.Booking;
using BookingService.Application.DTOs;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace BookingService.Application.Interfaces
{
    public interface IBookingRepository
    {
        Task<Booking?> GetAsync(Guid id, CancellationToken ct = default);
        Task<IReadOnlyList<Booking>> GetByGuestAsync(Guid guestId, int page, int pageSize, CancellationToken ct = default);
        Task<GuestHistory> GetHistoryAsync(Guid guestId, DateOnly today, int page, int pageSize, CancellationToken ct);
        Task AddAsync(Booking booking, CancellationToken ct = default);
        Task UpsertAsync(Booking booking, CancellationToken ct = default);
        Task<int> GetOccupancyPercentAsync(DateOnly from, DateOnly to, CancellationToken ct = default);
    }
}
