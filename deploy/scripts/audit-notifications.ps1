#requires -Version 7.4
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$cluster = @('--context','hotel-booking','-n','hotel-booking-local')
function Get-NotificationRows([string]$Service, [string]$Database, [string]$Query) {
    $rows = kubectl @cluster exec "deploy/$Service" -- psql -X -qAt -v ON_ERROR_STOP=1 -U postgres -d $Database -c "BEGIN READ ONLY; SELECT row_to_json(r) FROM ($Query) r; COMMIT;"
    foreach ($row in $rows) { $row | ConvertFrom-Json }
}
# Avoid database links or service credentials spanning both databases. Compare when idle.
$expected = @(Get-NotificationRows bookings-db booking @'
select b.id, b.status, b.guest_id, b.check_in_date, b.check_out_date,
       b.created_at_utc >= coalesce((select min(created_at) from booking_notifications),
                                   '-infinity'::timestamptz) as covered
from bookings b
'@)
$history = @(Get-NotificationRows notification-db notifications @'
select booking_id, guest_id, status, check_in, check_out from booking_notifications
where status not in ('Created','Reserved')
'@)
$byId = @{}
foreach ($b in $expected) { $byId[$b.id] = $b }
$seen = @{}
foreach ($n in $history) {
    $b = $byId[$n.booking_id]
    $key = "$($n.booking_id)/$($n.status)"
    if (!$b -or $b.guest_id -ne $n.guest_id -or $b.check_in_date -ne $n.check_in -or
        $b.check_out_date -ne $n.check_out -or $seen[$key] -or
        ($n.status -ne $b.status -and !($n.status -eq 'Confirmed' -and $b.status -eq 'Cancelled'))) {
        throw 'Unexpected owner, dates, status or duplicate notification.'
    }
    $seen[$key] = $true
}
$missing = @($expected | Where-Object {
    $_.covered -and $_.status -in 'Confirmed','Cancelled','Failed','Expired' -and !$seen["$($_.id)/$($_.status)"]
})
$jobs = Get-NotificationRows notification-db notifications @'
select count(*) filter (where sent_at is not null) sent,
       count(*) filter (where sent_at is null and skipped_at is null and failed_at is null) pending,
       count(*) filter (where failed_at is not null) failed from email_outbox
'@
Write-Host "Inbox: $($history.Count) verified, $($missing.Count) missing. Mailpit: $($jobs.sent) sent, $($jobs.pending) pending."
if ($missing.Count) { throw 'Wait for RabbitMQ delivery and retry the audit.' }
if ($jobs.failed) { throw "Failed test email deliveries: $($jobs.failed)" }
if ($jobs.pending) { Write-Warning 'Check mail delivery retries.' }
