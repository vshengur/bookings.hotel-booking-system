using System.Globalization;
using Npgsql;

namespace NotificationService;

public sealed record NoticeRetentionPolicy(int Days)
{
    public static NoticeRetentionPolicy Read(IConfiguration config)
    {
        var value = config["Retention:Days"] ?? "0";
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var days)
            || days > 3650 || value != days.ToString(CultureInfo.InvariantCulture))
            throw new InvalidOperationException("Retention:Days must be 0 (off) or 1–3650.");
        return new(days);
    }
}

public sealed class NoticeRetention(NpgsqlDataSource db, NoticeRetentionPolicy policy,
    ILogger<NoticeRetention> log) : BackgroundService
{
    private const int BatchSize = 250;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (policy.Days == 0) return;
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        do
        {
            try
            {
                var removed = 0;
                for (var i = 0; i < 20; i++)
                {
                    var count = await RunBatchAsync(stoppingToken);
                    removed += count;
                    if (count < BatchSize) break;
                }
                log.LogInformation("Notice retention: {Days} days, {Removed} removed", policy.Days, removed);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogWarning("Notice retention deferred until next cycle ({Error})", ex.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task<int> RunBatchAsync(CancellationToken ct)
    {
        if (policy.Days == 0) return 0;
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        // Use elapsed hours across DST changes. Match the lock order of erasure
        // and replay before taking row locks, skipping busy guests and bookings.
        await using var select = new NpgsqlCommand("""
            WITH candidates AS MATERIALIZED (
                SELECT n.id
                FROM booking_notifications n JOIN notice_retention r ON r.id=n.id
                WHERE n.created_at < now() - $1 * interval '24 hours'
                  AND r.last_activity < now() - $1 * interval '24 hours'
                ORDER BY n.created_at,n.id LIMIT $2
            )
            SELECT n.id FROM candidates c JOIN booking_notifications n ON n.id=c.id
            WHERE pg_try_advisory_xact_lock_shared(hashtextextended(n.guest_id::text, 1))
              AND pg_try_advisory_xact_lock(hashtextextended(n.booking_id::text, 2))
            FOR UPDATE OF n SKIP LOCKED
            """, connection, tx);
        select.Parameters.AddWithValue(policy.Days);
        select.Parameters.AddWithValue(BatchSize);
        var ids = new List<Guid>();
        await using (var rows = await select.ExecuteReaderAsync(ct))
            while (await rows.ReadAsync(ct)) ids.Add(rows.GetGuid(0));
        if (ids.Count == 0) return 0;

        foreach (var sql in new[] {
            """
            INSERT INTO retired_notices (notice_hash)
            SELECT notice_key(booking_id,status) FROM booking_notifications WHERE id=ANY($1)
            """,
            "DELETE FROM email_outbox WHERE notice_id=ANY($1)",
            "DELETE FROM booking_notifications WHERE id=ANY($1)"
        })
        {
            await using var cmd = new NpgsqlCommand(sql, connection, tx);
            cmd.Parameters.AddWithValue(ids.ToArray());
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
        return ids.Count;
    }
}
