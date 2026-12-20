using Bookings.Contracts;
using MassTransit;
using Npgsql;

namespace NotificationService;

public sealed record BookingNotice(Guid Id, Guid BookingId, string Status, DateOnly CheckIn,
    DateOnly CheckOut, DateTime CreatedAt, DateTime? ReadAt);

public sealed class BookingStatusConsumer(BookingInbox inbox) : IConsumer<BookingStatusChangedV1>
{
    public Task Consume(ConsumeContext<BookingStatusChangedV1> context) =>
        inbox.RecordAsync(context.Message, context.CancellationToken);
}

public sealed class BookingInbox(NpgsqlDataSource db)
{
    public async Task InitializeAsync(CancellationToken ct)
    {
        using var schema = new StreamReader(typeof(BookingInbox).Assembly
            .GetManifestResourceStream("NotificationService.Schema.sql")!);
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        await using var command = new NpgsqlCommand(await schema.ReadToEndAsync(ct), connection, tx);
        await command.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task RecordAsync(BookingStatusChangedV1 e, CancellationToken ct)
    {
        if (e.GuestId == Guid.Empty || e.BookingId == Guid.Empty || e.EventId == Guid.Empty ||
            e.OccurredAt.Kind != DateTimeKind.Utc || e.CheckIn == default)
            throw new InvalidDataException("Invalid booking status event");

        // Acknowledge RabbitMQ only after committing both the inbox and the SMTP job.
        await using var cmd = db.CreateCommand("""
            WITH inserted AS (
                INSERT INTO booking_notifications (id, booking_id, guest_id, status, check_in, check_out, created_at, pms_number)
                VALUES ($1,$2,$3,$4,$5,$6,$7,$8)
                ON CONFLICT (booking_id, status) DO NOTHING
                RETURNING id, guest_id
            )
            INSERT INTO email_outbox (notice_id)
            SELECT i.id FROM inserted i LEFT JOIN notification_preferences p USING (guest_id)
            WHERE coalesce(p.email_enabled, true)
            """);
        foreach (var value in new object[] { e.EventId, e.BookingId, e.GuestId, e.Status, e.CheckIn, e.CheckOut, e.OccurredAt })
            cmd.Parameters.Add(new NpgsqlParameter { Value = value });
        cmd.Parameters.Add(new NpgsqlParameter {
            NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text,
            Value = e.Status == "Confirmed" && !string.IsNullOrWhiteSpace(e.PmsNumber) ? e.PmsNumber : DBNull.Value
        });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public Task<List<BookingNotice>> RecentAsync(Guid guestId, CancellationToken ct) =>
        ReadAsync(guestId, false, ct);

    public Task<List<BookingNotice>> ExportAsync(Guid guestId, CancellationToken ct) =>
        ReadAsync(guestId, true, ct);

    private async Task<List<BookingNotice>> ReadAsync(Guid guestId, bool export, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("""
            SELECT id, booking_id, status, check_in, check_out, created_at, read_at
            FROM booking_notifications WHERE guest_id = $1 AND ($2 OR status NOT IN ('Created','Reserved'))
            ORDER BY created_at DESC, id DESC LIMIT CASE WHEN $2 THEN NULL ELSE 30 END
            """);
        cmd.Parameters.AddWithValue(guestId);
        cmd.Parameters.AddWithValue(export);
        await using var rows = await cmd.ExecuteReaderAsync(ct);
        var result = new List<BookingNotice>();
        while (await rows.ReadAsync(ct))
            result.Add(new(rows.GetGuid(0), rows.GetGuid(1), rows.GetString(2),
                rows.GetFieldValue<DateOnly>(3), rows.GetFieldValue<DateOnly>(4),
                rows.GetDateTime(5), rows.IsDBNull(6) ? null : rows.GetDateTime(6)));
        return result;
    }

    public async Task<bool> MarkReadAsync(Guid guestId, Guid id, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("""
            UPDATE booking_notifications SET read_at = coalesce(read_at, now())
            WHERE id = $1 AND guest_id = $2 AND status NOT IN ('Created','Reserved')
            """);
        cmd.Parameters.AddWithValue(id);
        cmd.Parameters.AddWithValue(guestId);
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    public async Task<bool> EmailEnabledAsync(Guid owner, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("SELECT email_enabled FROM notification_preferences WHERE guest_id=$1");
        cmd.Parameters.AddWithValue(owner);
        return await cmd.ExecuteScalarAsync(ct) is not false;
    }

    public async Task EraseAsync(Guid owner, CancellationToken ct)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        foreach (var sql in new[] {
            "SELECT pg_advisory_xact_lock(hashtextextended($1::text, 1))",
            "INSERT INTO closed_guests VALUES (sha256(uuid_send($1))) ON CONFLICT DO NOTHING",
            "DELETE FROM email_outbox WHERE notice_id IN (SELECT id FROM booking_notifications WHERE guest_id=$1)",
            "DELETE FROM booking_notifications WHERE guest_id=$1",
            "DELETE FROM notification_preferences WHERE guest_id=$1"
        })
        {
            await using var cmd = new NpgsqlCommand(sql, connection, tx);
            cmd.Parameters.AddWithValue(owner);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
    }

    public async Task SetEmailAsync(Guid owner, bool enabled, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("""
            INSERT INTO notification_preferences (guest_id, email_enabled) VALUES ($1,$2)
            ON CONFLICT (guest_id) DO UPDATE SET email_enabled = EXCLUDED.email_enabled
            """);
        cmd.Parameters.AddWithValue(owner);
        cmd.Parameters.AddWithValue(enabled);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
