using System.Net.Mail;
using Bookings.Guests;
using Npgsql;

namespace NotificationService;

public static class BookingEmail
{
    public static MailMessage Render(Guid id, Guid owner, Guid booking, string status, DateOnly arrival, DateOnly departure,
        string? pmsNumber = null)
    {
        var (subject, details) = status switch
        {
            "Created" => ("Booking created", "Complete payment within 15 minutes to keep your room."),
            // The saga enters Reserved only after PaymentAuthorized, before PMS confirmation.
            "Reserved" => ("Payment received", "Your payment was received. Booking confirmation will follow."),
            "Confirmed" => ("Booking confirmed", "Your room is reserved for your stay."),
            "Cancelled" => ("Booking cancelled", "Your reservation has been cancelled."),
            "Expired" => ("Reservation expired", "The payment window has closed. You can book again."),
            "Failed" => ("Booking unsuccessful", "The booking could not be completed. Your room was released."),
            _ => throw new ArgumentOutOfRangeException(nameof(status))
        };
        var confirmation = status == "Confirmed" && !string.IsNullOrWhiteSpace(pmsNumber)
            ? $"<p>Confirmation number: {System.Net.WebUtility.HtmlEncode(pmsNumber)}</p>"
            : string.Empty;
        // No real email addresses or external SMTP destinations in the local environment.
        var mail = new MailMessage("bookings@hotel.test", $"{owner:N}@guest.test", subject,
            $"<h1>{subject}</h1><p>{details}</p>{confirmation}<p>Booking {booking}</p><p>{arrival:yyyy-MM-dd} – {departure:yyyy-MM-dd}</p>")
            { IsBodyHtml = true };
        mail.Headers.Add("Message-ID", $"<{id:N}@hotel.test>");
        return mail;
    }
}

public sealed class MailpitDelivery(NpgsqlDataSource db, IGuestDirectory guests, ILogger<MailpitDelivery> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (await DeliverNextAsync(stoppingToken)) continue;
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogWarning(ex, "Cannot process mail outbox");
            }
            await Task.Delay(1000, stoppingToken);
        }
    }

    public async Task<bool> DeliverNextAsync(CancellationToken ct)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        await using var select = new NpgsqlCommand("""
            SELECT n.id, n.guest_id, n.booking_id, n.status, n.check_in, n.check_out,
                   coalesce(p.email_enabled, true), n.pms_number, o.guest_lookup
            FROM email_outbox o JOIN booking_notifications n ON n.id=o.notice_id
            LEFT JOIN notification_preferences p ON p.guest_id=n.guest_id
            WHERE o.sent_at IS NULL AND o.skipped_at IS NULL AND o.failed_at IS NULL AND o.retry_at <= now()
            ORDER BY o.retry_at, n.created_at LIMIT 1 FOR UPDATE OF o SKIP LOCKED
            """, connection, tx);
        await using var row = await select.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct)) return false;
        var id = row.GetGuid(0);
        var enabled = row.GetBoolean(6);
        var owner = row.GetGuid(1);
        var lookup = row.IsDBNull(8) ? null : row.GetString(8);
        using var message = BookingEmail.Render(id, owner, row.GetGuid(2), row.GetString(3),
            row.GetFieldValue<DateOnly>(4), row.GetFieldValue<DateOnly>(5), row.IsDBNull(7) ? null : row.GetString(7));
        await row.CloseAsync();
        var outcome = "skipped";
        string? error = null;
        if (enabled)
        {
            if (lookup is not ("found" or "missing"))
                lookup = await guests.LookupAsync(owner, ct);
            if (lookup is "unavailable" or "invalid")
            {
                // Directory failures must not consume SMTP attempts or block later jobs.
                await using var retry = new NpgsqlCommand("""
                    UPDATE email_outbox SET guest_lookup=$2, lookup_failures=lookup_failures+1,
                        last_error='GuestLookup', retry_at=clock_timestamp()+interval '1 minute'
                    WHERE notice_id=$1
                    """, connection, tx);
                retry.Parameters.AddWithValue(id);
                retry.Parameters.AddWithValue(lookup);
                await retry.ExecuteNonQueryAsync(ct);
                await tx.CommitAsync(ct);
                log.LogWarning("Retrying guest lookup in one minute ({Outcome})", lookup);
                return true;
            }
            using var smtp = new SmtpClient("mailpit", 1025);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            try
            {
                await smtp.SendMailAsync(message, timeout.Token);
                outcome = "sent";
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogWarning(ex, "Mailpit delivery failed for notice {NoticeId}", id);
                error = ex.GetType().Name;
                outcome = "error";
            }
        }
        await using var finish = new NpgsqlCommand("""
            UPDATE email_outbox SET
                attempts=attempts+CASE WHEN $2='skipped' THEN 0 ELSE 1 END,
                sent_at=CASE WHEN $2='sent' THEN now() END,
                skipped_at=CASE WHEN $2='skipped' THEN now() END,
                failed_at=CASE WHEN $2='error' AND attempts>=2 THEN now() END,
                retry_at=now()+make_interval(secs=>5 << least(attempts, 6)),
                last_error=$3, guest_lookup=$4
            WHERE notice_id=$1
            """, connection, tx);
        finish.Parameters.AddWithValue(id);
        finish.Parameters.AddWithValue(outcome);
        finish.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text, Value = (object?)error ?? DBNull.Value });
        finish.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text, Value = (object?)lookup ?? DBNull.Value });
        await finish.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }
}
