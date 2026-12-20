using Microsoft.EntityFrameworkCore;
using PaymentService.Infrastructure.Persistence;

namespace PaymentService.API.Services;

public enum OutcomeResult { Accepted, Conflict, NotReady }

// A single payment intent has one final result in the test PSP.
public sealed class PaymentOutcomeService(PaymentDbContext db)
{
    public async Task<OutcomeResult> RecordAsync(string eventId, Guid bookingId, string status, CancellationToken ct)
    {
        var existing = await db.WebhookEvents.AsNoTracking().SingleOrDefaultAsync(x => x.EventId == eventId, ct);
        if (existing != null) return Replay(existing, bookingId, status);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var intents = db.PaymentIntents.Where(x => x.BookingId == bookingId);
        var outcome = status switch
        {
            "Succeeded" => "succeeded",
            "Failed" => "failed",
            _ => throw new ArgumentOutOfRangeException(nameof(status))
        };
        // The conditional write serializes simultaneous deliveries with different event IDs.
        // Legacy releases wrote the result only to the outbox. A new event ID
        // must not allow a second outcome on an already settled booking.
        var changed = await intents.Where(x => x.Status == "created" &&
                !db.WebhookEvents.Any(e => e.BookingId == x.BookingId))
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.Status, outcome), ct);
        if (changed == 0)
        {
            var current = await intents.Select(x => x.Status).SingleOrDefaultAsync(ct);
            if (current is null or "pending") return OutcomeResult.NotReady;
            existing = await db.WebhookEvents.AsNoTracking().SingleOrDefaultAsync(x => x.EventId == eventId, ct);
            if (existing != null) return Replay(existing, bookingId, status);
            if (current == "created")
            {
                var history = db.WebhookEvents.Where(e => e.BookingId == bookingId);
                return await history.AnyAsync(ct) && !await history.AnyAsync(e => e.Status != status, ct)
                    ? OutcomeResult.Accepted : OutcomeResult.Conflict;
            }
            return current == outcome ? OutcomeResult.Accepted : OutcomeResult.Conflict;
        }

        var webhook = new WebhookEvent
        {
            EventId = eventId, BookingId = bookingId, Status = status,
            MessageId = Guid.NewGuid(), CreatedAt = DateTime.UtcNow
        };
        db.WebhookEvents.Add(webhook);
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException)
        {
            await transaction.RollbackAsync(ct);
            existing = await db.WebhookEvents.AsNoTracking().SingleOrDefaultAsync(x => x.EventId == eventId, ct);
            if (existing == null) throw;
            return Replay(existing, bookingId, status);
        }
        finally { db.Entry(webhook).State = EntityState.Detached; }
        return OutcomeResult.Accepted;
    }

    private static OutcomeResult Replay(WebhookEvent existing, Guid bookingId, string status) =>
        existing.BookingId == bookingId && existing.Status == status ? OutcomeResult.Accepted : OutcomeResult.Conflict;
}
