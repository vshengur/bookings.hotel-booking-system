#requires -Version 7.4
<#
Verify a single run against the local inbox without reading a user's credentials.
Use the start time from before pressing Start. Run when mail delivery is idle.
#>
param(
    [Parameter(Mandatory)][DateTimeOffset]$Since,
    [switch]$FullLifecycle,
    [switch]$RequireGuestProfile,
    [switch]$RequireConfirmationTime
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$cluster = @('--context','hotel-booking','-n','hotel-booking-local')
$start = $Since.UtcDateTime.ToString('o')
$subjects = @{
    Created='Booking created'
    Reserved='Payment received'
    Confirmed='Booking confirmed'
    Cancelled='Booking cancelled'
    Failed='Booking unsuccessful'
    Expired='Reservation expired'
}

function Get-RunRows([string]$Service, [string]$Database, [string]$Query) {
    $rows = kubectl @cluster exec "deploy/$Service" -- psql -XqAt -v ON_ERROR_STOP=1 -U postgres -d $Database -c "BEGIN READ ONLY; SELECT row_to_json(r) FROM ($Query) r; COMMIT;"
    foreach ($row in $rows) { $row | ConvertFrom-Json }
}
function Get-LocalMail([string]$Path) {
    Invoke-RestMethod -NoProxy -MaximumRedirection 0 -TimeoutSec 10 -Uri "http://127.0.0.1:8025/api/v1/$Path"
}

# This scenario assumes email is enabled, and no other tests run in the selected window.
$bookings = @(Get-RunRows bookings-db booking @"
select id, guest_id, status, check_in_date, check_out_date,
       extract(epoch from confirmed_at_utc) confirmed_epoch,
       confirmed_at_utc between created_at_utc and coalesce(cancelled_at_utc, now()) as valid_time
  from bookings where created_at_utc >= timestamptz '$start'
"@)
if (!$bookings.Count) { throw 'No bookings in this time window.' }
$events = @(Get-RunRows notification-db notifications @"
select n.id, n.booking_id, n.guest_id, n.status, n.check_in, n.check_out, n.pms_number,
       to_jsonb(o)->>'guest_lookup' as guest_lookup,
       o.sent_at is not null as sent, extract(epoch from n.created_at) as created_epoch
  from booking_notifications n left join email_outbox o on o.notice_id=n.id
 where n.created_at >= timestamptz '$start'
"@)
$expected = @{}
foreach ($booking in $bookings) {
    $items = @($events | Where-Object booking_id -eq $booking.id)
    if ($RequireConfirmationTime) {
        $confirmedEvent = @($items | Where-Object status -eq 'Confirmed')
        if ($confirmedEvent.Count) {
            if ($confirmedEvent.Count -ne 1 -or !$booking.valid_time -or
                $booking.confirmed_epoch -gt $confirmedEvent[0].created_epoch) {
                throw 'Missing or inconsistent confirmation timestamp.'
            }
        } elseif ($null -ne $booking.confirmed_epoch) {
            throw 'Unexpected confirmation timestamp without a confirmation event.'
        }
    }
    if ('Created' -notin $items.status) { throw 'Booking creation email missing.' }
    if ($booking.status -in 'Confirmed','Cancelled','Failed','Expired' -and $booking.status -notin $items.status) {
        throw "Missing $($booking.status) mail event."
    }
    if ($booking.status -eq 'Confirmed' -and 'Reserved' -notin $items.status) { throw 'Missing payment receipt.' }
    if ($FullLifecycle) {
        $required = @('Created', $booking.status)
        if ($booking.status -eq 'Confirmed') { $required += 'Reserved' }
        if (Compare-Object $required $items.status) { throw "Unexpected email types for $($booking.status)." }
    }
    foreach ($item in $items) {
        if (!$item.sent -or !$subjects.ContainsKey($item.status)) { throw 'Unsent or unknown mail event.' }
        if ($RequireGuestProfile -and $item.guest_lookup -ne 'found') { throw 'Guest profile was not resolved by gRPC.' }
        if ($item.guest_id -ne $booking.guest_id -or $item.check_in -ne $booking.check_in_date -or
            $item.check_out -ne $booking.check_out_date) { throw 'Mail event does not match booking.' }
        $key = ([guid]$item.id).ToString('N') + '@hotel.test'
        $expected.Add($key, $item)
    }
}
if ($events.Count -ne $expected.Count) { throw 'Unexpected events. Check the start time.' }
if ($FullLifecycle) {
    $states = ($bookings.status | Sort-Object) -join ','
    if ($states -ne 'Cancelled,Confirmed,Expired,Failed' -or $events.Count -ne 9) {
        throw 'Expected exactly four bookings and nine messages in the completed lifecycle.'
    }
} else {
    # Quick payment check cancels the paid booking after confirming it.
    $states = ($bookings.status | Sort-Object) -join ','
    $confirmed = @($events | Where-Object status -eq 'Confirmed')
    if ($states -ne 'Cancelled,Cancelled,Cancelled,Failed' -or $confirmed.Count -ne 1) {
        throw 'Expected four completed quick-check bookings, including one confirmation.'
    }
    $paid = @($events | Where-Object booking_id -eq $confirmed[0].booking_id)
    if (Compare-Object @('Created','Reserved','Confirmed','Cancelled') $paid.status) {
        throw 'Expected payment, PMS confirmation and subsequent cancellation for the same booking.'
    }
}

$seen = @{}
$seconds = 0
$offset = 0
do {
    $page = Get-LocalMail "messages?limit=100&start=$offset"
    foreach ($message in $page.messages) {
        $key = $message.MessageID
        if (!$expected.ContainsKey($key)) {
            if ($message.From.Address -eq 'bookings@hotel.test' -and [DateTimeOffset]$message.Created -ge $Since) {
                throw 'Unexpected booking email in the selected time window.'
            }
            continue
        }
        if ($seen.ContainsKey($key)) { throw 'Duplicate Message-ID in Mailpit.' }
        $seen[$key] = $true
        $item = $expected[$key]
        # SMTP acceptance can occur after the worker timestamps the outbox row.
        $received = ([DateTimeOffset]$message.Created).ToUnixTimeMilliseconds() / 1000.0
        $elapsed = $received - $item.created_epoch
        if ($elapsed -lt -0.001) { throw 'Mailpit received a message before its event was created.' }
        $seconds = [math]::Max([double]$seconds, [double]$elapsed)
        $mail = Get-LocalMail ('message/' + [uri]::EscapeDataString($message.ID))
        if ($item.status -eq 'Confirmed') {
            $simulated = 'PMS-' + ([guid]$item.booking_id).ToString('N')
            if ($item.pms_number -cne $simulated -or !$mail.HTML.Contains("Confirmation number: $simulated</p>")) {
                throw 'Missing or incorrect simulated PMS number.'
            }
        } elseif ($null -ne $item.pms_number -or $mail.HTML.Contains('Confirmation number:')) {
            throw 'Unexpected PMS number outside the confirmation.'
        }
        $recipient = ([guid]$item.guest_id).ToString('N') + '@guest.test'
        if ($mail.MessageID -ne $key -or $mail.From.Address -ne 'bookings@hotel.test' -or
            $mail.To.Count -ne 1 -or $mail.To[0].Address -ne $recipient -or $mail.Cc.Count -or $mail.Bcc.Count -or
            $mail.Subject -cne $subjects[$item.status] -or !$mail.HTML.Contains("<h1>$($mail.Subject)</h1>") -or
            !$mail.HTML.Contains($item.booking_id) -or
            !$mail.HTML.Contains($item.check_in) -or !$mail.HTML.Contains($item.check_out)) {
            throw "Unexpected recipient or content for $($item.status)."
        }
    }
    $offset += $page.messages.Count
    if (!$page.messages.Count -and $offset -lt $page.total) { throw 'Incomplete Mailpit page.' }
} while ($offset -lt $page.total)
if ($seen.Count -ne $expected.Count) { throw "Mailpit has $($seen.Count) of $($expected.Count) expected messages." }
if ($seconds -gt 30) { throw 'A test email exceeded the 30-second delivery target.' }
$max = [math]::Round($seconds, 2)
Write-Host "PASS $($seen.Count) unique emails for $($bookings.Count) bookings. Longest delivery $max s."
