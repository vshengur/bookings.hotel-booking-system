using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace NotificationService.Controllers;

[ApiController]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class EmailMetricsController(NpgsqlDataSource db) : ControllerBase
{
    [HttpGet("/api/notifications/metrics")]
    public async Task<IActionResult> Metrics(CancellationToken ct)
    {
        if (!User.IsInRole("admin")) return StatusCode(StatusCodes.Status403Forbidden);
        // One consistent snapshot of the durable log, including retries across restarts.
        await using var query = db.CreateCommand("""
            SELECT a.attempts + c.attempts, a.sent + c.sent, a.failed + c.failed,
                   a.skipped + c.skipped, a.pending, a.lookup_failures + c.lookup_failures,
                   a.found + c.found, a.missing + c.missing
            FROM retired_mail_counts c CROSS JOIN (
            SELECT coalesce(sum(attempts), 0),
                   count(*) FILTER (WHERE sent_at IS NOT NULL),
                   count(*) FILTER (WHERE failed_at IS NOT NULL),
                   count(*) FILTER (WHERE skipped_at IS NOT NULL),
                   count(*) FILTER (WHERE sent_at IS NULL AND failed_at IS NULL AND skipped_at IS NULL),
                   coalesce(sum(lookup_failures), 0),
                   count(*) FILTER (WHERE guest_lookup='found'),
                   count(*) FILTER (WHERE guest_lookup='missing')
            FROM email_outbox
            ) a(attempts, sent, failed, skipped, pending, lookup_failures, found, missing)
            """);
        await using var row = await query.ExecuteReaderAsync(ct);
        await row.ReadAsync(ct);
        var attempts = row.GetInt64(0);
        var accepted = row.GetInt64(1);
        return Content(FormattableString.Invariant($"""
            # HELP notification_email_attempts_total Recorded SMTP attempts, including retries.
            # TYPE notification_email_attempts_total counter
            notification_email_attempts_total {attempts}
            # HELP notification_email_accepted_total Messages accepted by SMTP.
            # TYPE notification_email_accepted_total counter
            notification_email_accepted_total {accepted}
            # HELP notification_email_errors_total Unsuccessful SMTP attempts, including retries.
            # TYPE notification_email_errors_total counter
            notification_email_errors_total {attempts - accepted}
            # HELP notification_email_failed_total Messages that exhausted all retries.
            # TYPE notification_email_failed_total counter
            notification_email_failed_total {row.GetInt64(2)}
            # HELP notification_email_skipped_total Queued messages skipped after opt-out.
            # TYPE notification_email_skipped_total counter
            notification_email_skipped_total {row.GetInt64(3)}
            # HELP notification_email_pending Messages awaiting an attempt or retry.
            # TYPE notification_email_pending gauge
            notification_email_pending {row.GetInt64(4)}
            # HELP notification_guest_lookup_errors_total Guest lookups scheduled for retry.
            # TYPE notification_guest_lookup_errors_total counter
            notification_guest_lookup_errors_total {row.GetInt64(5)}
            # HELP notification_guest_lookup_found_total Email jobs with a resolved guest profile.
            # TYPE notification_guest_lookup_found_total counter
            notification_guest_lookup_found_total {row.GetInt64(6)}
            # HELP notification_guest_lookup_missing_total Test emails for guests without a profile.
            # TYPE notification_guest_lookup_missing_total counter
            notification_guest_lookup_missing_total {row.GetInt64(7)}

            """), "text/plain; version=0.0.4; charset=utf-8");
    }
}
