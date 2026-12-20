#requires -Version 7.4
# Read-only assertions for one full /poc-check run. No Google tokens required.
param(
    [Parameter(Mandatory)][DateTimeOffset]$Since,
    [Parameter(Mandatory)][ValidateSet('Held','Completed')][string]$Phase,
    [switch]$LegacyConfirmationTime
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$cluster = @('--context','hotel-booking','-n','hotel-booking-local')
$start = $Since.UtcDateTime.ToString('o')
function Read-ScenarioRows($Service, $Database, $Query) {
    $sql = "BEGIN READ ONLY; SELECT row_to_json(r) FROM ($Query) r; COMMIT;"
    kubectl @cluster exec "deploy/$Service" -- psql -XqAt -v ON_ERROR_STOP=1 -U postgres -d $Database -c $sql |
        ForEach-Object { $_ | ConvertFrom-Json }
}
$bookings = @(Read-ScenarioRows bookings-db booking @"
select b.id, b.status, b.hold_minutes * 60 ttl, b.guest_id, b.check_in_date arrival, b.check_out_date departure,
       extract(epoch from b.created_at_utc) created, extract(epoch from now()-b.created_at_utc) age,
       extract(epoch from now()-b.confirmed_at_utc) paid_age, count(i.room_id) items, min(i.room_id) room
from bookings b left join booking_line_items i on b.id=i.booking_id
where b.created_at_utc >= timestamptz '$start' group by b.id
"@)
$held = $Phase -eq 'Held'
$pendingStatus = if ($held) { 'AwaitingPayment' } else { 'Expired' }
$expected = @($pendingStatus,'Confirmed','Failed','Cancelled')
if ($bookings.Count -ne 4 -or (Compare-Object $expected $bookings.status) -or
    @($bookings | Where-Object { $_.items -ne 1 }).Count -or
    @($bookings.room | Sort-Object -Unique).Count -ne 4 -or
    @($bookings.guest_id | Sort-Object -Unique).Count -ne 1 -or
    @($bookings.arrival | Sort-Object -Unique).Count -ne 1 -or
    @($bookings.departure | Sort-Object -Unique).Count -ne 1) {
    throw "Expected one full lifecycle in phase $Phase. Found $($bookings.status -join ', ')."
}
$ids = ($bookings | ForEach-Object { "'$([guid]$_.id)'" }) -join ','
$inventory = @(Read-ScenarioRows room-db room_service_db @"
select booking_reference id, room_id room, status, check_in_date::date arrival, check_out_date::date departure,
       extract(epoch from reserved_until at time zone 'UTC') deadline
from room_availabilities where booking_reference in ($ids)
"@)
$payments = @(Read-ScenarioRows payment-db payment @"
select booking_id id, status from payment_intents where booking_id in ($ids)
"@)
foreach ($booking in $bookings) {
    $rows = @($inventory | Where-Object id -eq $booking.id)
    $intent = @($payments | Where-Object id -eq $booking.id)
    $expectedPayment = switch ($booking.status) {
        'AwaitingPayment' { 'created' }
        'Confirmed' { 'succeeded' }
        'Failed' { 'failed' }
        default { 'cancelled' }
    }
    if ($intent.Count -ne 1 -or $intent[0].status -ne $expectedPayment) {
        throw "Unexpected payment for $($booking.status)."
    }
    if ($booking.status -in 'Failed','Cancelled','Expired') {
        if ($rows.Count) { throw "Reservation retained for $($booking.status)." }
        continue
    }
    if ($rows.Count -ne 1 -or $rows[0].status -ne 'reserved' -or $rows[0].room -ne $booking.room -or
        $rows[0].arrival -ne $booking.arrival -or $rows[0].departure -ne $booking.departure) {
        throw "Inventory mismatch for $($booking.status)."
    }
    if ($booking.status -eq 'AwaitingPayment') {
        $ttl = $rows[0].deadline - $booking.created
        if ($booking.age -ge $booking.ttl -or [math]::Abs($ttl - $booking.ttl) -gt 0.001) { throw "Unexpected hold TTL or age." }
        Write-Host "Temporary reservation TTL $([math]::Round($ttl,3)) s."
    } else {
        if ($null -ne $rows[0].deadline) { throw 'Confirmed reservation still has a deadline.' }
        $age = $booking.paid_age
        if ($null -eq $age -and $LegacyConfirmationTime) {
            # Releases through 31 did not populate confirmed_at_utc. Never rewrite history.
            $confirmation = @(Read-ScenarioRows notification-db notifications @"
select extract(epoch from now()-created_at) age from booking_notifications
where booking_id='$([guid]$booking.id)' and status='Confirmed'
"@)
            if ($confirmation.Count -ne 1) { throw 'Expected one legacy confirmation event.' }
            Write-Warning 'Using the legacy Confirmed event timestamp.'
            $age = $confirmation[0].age
        }
        if ($null -eq $age -or $age -lt 0 -or $age -gt ($booking.age + 10)) { throw 'Missing or invalid confirmation timestamp.' }
        if (!$held -and $age -lt ($booking.ttl + 60)) { throw 'Wait one payment window plus a minute after confirmation.' }
    }
}
if (!$held) {
    $expired = $bookings | Where-Object status -eq 'Expired'
    $event = @(Read-ScenarioRows notification-db notifications @"
select extract(epoch from created_at) occurred from booking_notifications
where booking_id='$([guid]$expired.id)' and status='Expired'
"@)
    if ($event.Count -ne 1 -or $event[0].occurred - $expired.created -lt $expired.ttl) {
        throw 'Missing, duplicate or premature expiry notification.'
    }
    Write-Host "Expiry notification after $([math]::Round(($event[0].occurred - $expired.created),3)) s."
}
Write-Host "PASS $Phase, four bookings, matching inventory and payments."
