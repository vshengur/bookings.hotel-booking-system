using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BookingService.Application.Abstractions;
using BookingService.Application.DTOs;
using BookingService.Application.Interfaces;
using BookingService.Domain.Aggregates.Booking;
using Bookings.Common.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace BookingService.Infrastructure.Persistence;

public sealed record StayRow(Guid Id, string[] Rooms, DateOnly Arrival, DateOnly Departure, int Adults, int Children,
    BookingStatus Status, DateTime? CheckedInAtUtc, DateTime? CheckedOutAtUtc, bool CanCheckIn, bool CanCheckOut);
public sealed record Receipts(string Currency, decimal Gross, decimal Refunded, decimal Net);
public sealed record StayPage(StayRow[] Stays, int Total, IReadOnlyList<Receipts>? Payments);

public sealed class StayRegister(BookingDbContext db, TimeProvider clock, IGuestSpending spending)
{
    public const int PageSize = 25;

    // Платёж относится ко всей брони. Не выдаём часть брони с номерами из другого отеля.
    private IQueryable<Booking> Scoped(long[] ids) => db.Bookings
        .Where(b => b.Items.Any(i => ids.Contains(i.RoomId)) && b.Items.All(i => ids.Contains(i.RoomId)));

    public async Task<StayPage> ReadAsync(Dictionary<long, string> rooms, DateOnly start, DateOnly end,
        int page, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        await using var snapshot = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var matches = Scoped(rooms.Keys.ToArray()).AsNoTracking()
            .Where(b => b.CheckInDate < end && b.CheckOutDate >= start);
        var count = await matches.CountAsync(ct);
        var ids = await matches.Where(b => b.CheckInDate >= start).Select(b => b.Id).ToArrayAsync(ct);
        var results = await matches.OrderBy(b => b.CheckInDate).ThenBy(b => b.Id)
            .Skip((page - 1) * PageSize).Take(PageSize).Include(b => b.Items).ToListAsync(ct);
        await snapshot.CommitAsync(ct);
        var rows = results.Select(b => new StayRow(b.Id,
            b.Items.Select(i => i.RoomId).Distinct().Order().Select(id => rooms[id]).ToArray(),
            b.CheckInDate, b.CheckOutDate, b.Items.Sum(i => i.Adults), b.Items.Sum(i => i.Children),
            b.Status, b.CheckedInAtUtc, b.CheckedOutAtUtc, b.CanCheckIn(today), b.CanCheckOut(today))).ToArray();
        var payments = await spending.GetPaymentsAsync(ids, ct);
        return new StayPage(rows, count, payments == null ? null : Summarize(payments));
    }

    // Полный возврат меняет статус исходного платежа. Группируем по плановой дате заезда, а не по дате операции.
    public static Receipts[] Summarize(IEnumerable<ExportPayment> payments) => payments
        .Where(p => p.Status is "succeeded" or "refunded")
        .GroupBy(p => p.Currency.ToUpperInvariant()).OrderBy(g => g.Key)
        .Select(g => {
            var gross = g.Sum(p => (decimal)p.AmountMinor) / 100m;
            var refunded = g.Where(p => p.Status == "refunded").Sum(p => (decimal)p.AmountMinor) / 100m;
            return new Receipts(g.Key, gross, refunded, gross - refunded);
        }).ToArray();

    public async Task RegisterAsync(long[] rooms, Guid id, bool arrival, Guid staff, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Та же блокировка, что и у отмены. При ожидающем освобождении номера заселять нельзя.
        if (!await Scoped(rooms).AnyAsync(b => b.Id == id, ct)) throw new BookingNotFoundException(id);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM bookings WHERE id={id} FOR UPDATE", ct);
        var booking = await Scoped(rooms).SingleOrDefaultAsync(b => b.Id == id, ct)
            ?? throw new BookingNotFoundException(id);
        if (await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM pending_inventory_transitions WHERE booking_id={id}) AS "Value"
            """).SingleAsync(ct))
            throw new BusinessRuleException("Inventory transition in progress.");
        booking.RegisterStay(arrival, staff, clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }
}
