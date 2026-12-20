#requires -Version 7.4
[CmdletBinding()]
param([switch]$Details)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$cluster = @('--context','hotel-booking','-n','hotel-booking-local')

# Separate read-only snapshots. Run between test scenarios to avoid transient mismatches.
function Read-LocalRows([string]$Service, [string]$Database, [string]$Query) {
    $rows = kubectl @cluster exec "deploy/$Service" -- psql -X -qAt -v ON_ERROR_STOP=1 -U postgres -d $Database -c "BEGIN READ ONLY; SELECT row_to_json(r) FROM ($Query) r; COMMIT;"
    foreach ($row in $rows) { $row | ConvertFrom-Json }
}

$journal = Read-LocalRows bookings-db booking @'
select to_regclass('pending_inventory_transitions') is not null as installed,
       to_regclass('booking_notifications') is not null as inbox
'@
if ($journal.installed) {
    $pending = @(Read-LocalRows bookings-db booking @'
select booking_id, target, attempts, retry_at, floor(extract(epoch from now()-created_at)) as age_seconds
from pending_inventory_transitions order by created_at
'@)
    Write-Host "Pending inventory transitions: $($pending.Count)"
    if ($Details) { $pending | Format-Table -AutoSize }
    if ($pending.Count) { Write-Warning 'Recovery in progress. Repeat the audit when the journal is empty.' }
}
$gateway = kubectl @cluster get configmap booking-gateway-config -o 'jsonpath={.data.gateway\.conf}'
if ($gateway -match 'notification_api') {
    & "$PSScriptRoot/audit-notifications.ps1"
} elseif ($journal.inbox) {
    # Start coverage with the first actual notice. No historical notifications were backfilled.
    $notices = Read-LocalRows bookings-db booking @'
with coverage as (select min(created_at) as since from booking_notifications)
select (select count(*) from booking_notifications) as total,
       (select count(*) from booking_notifications n join bookings b on b.id = n.booking_id
         where n.guest_id <> b.guest_id or
               (n.status <> b.status and not (n.status = 'Confirmed' and b.status = 'Cancelled'))) as invalid,
       (select count(*) from bookings b cross join coverage
         where b.created_at_utc >= coverage.since
           and b.status in ('Confirmed','Cancelled','Expired','Failed')
           and not exists (select 1 from booking_notifications n
                            where n.booking_id=b.id and n.status=b.status and n.guest_id=b.guest_id)) as missing
'@
    Write-Host "Booking notifications: $($notices.total), invalid: $($notices.invalid), missing: $($notices.missing)"
    if ($notices.invalid -or $notices.missing) { throw 'Check notification recipients and booking statuses.' }
}
$bookings = @(Read-LocalRows bookings-db booking @'
select b.id, b.status, string_agg(distinct i.room_id::text, ',' order by i.room_id::text) rooms,
       b.check_in_date::date arrival, b.check_out_date::date departure
from bookings b left join booking_line_items i on i.booking_id=b.id group by b.id
'@)
$payments = @(Read-LocalRows payment-db payment @'
select coalesce(p.booking_id,e.booking_id) id, p.status, p.provider_ref like 'poc-stub-%' simulated,
       p.created_at < timestamptz '2026-12-19 12:45:00+00' as before_fix,
       count(e.event_id) events, count(e.published_at) published, min(e.status) outcome
from payment_intents p full join webhook_events e on p.booking_id=e.booking_id
group by p.id,coalesce(p.booking_id,e.booking_id)
'@)
$rooms = @(Read-LocalRows room-db room_service_db @'
select booking_reference id, string_agg(room_id::text, ',' order by room_id::text) rooms,
       bool_and(status='reserved' and reserved_until is null) permanent,
       min(check_in_date::date) arrival, max(check_out_date::date) departure,
       count(distinct (check_in_date,check_out_date)) periods
from room_availabilities where booking_reference is not null group by booking_reference
'@)

$ids = @($bookings + $payments + $rooms | ForEach-Object { $_.id } | Where-Object { $_ } | Sort-Object -Unique)
$result = foreach ($id in $ids) {
    $b = @($bookings | Where-Object id -eq $id)
    $p = @($payments | Where-Object id -eq $id)
    $r = @($rooms | Where-Object id -eq $id)
    $expected = $null
    if ($b.Count -eq 1 -and $p.Count -eq 1 -and $p[0].simulated -and
        $p[0].published -eq $p[0].events -and $p[0].events -le 1) {
        $event = $p[0].outcome
        if ($b[0].status -eq 'Confirmed' -and $event -eq 'Succeeded' -and $r.Count -eq 1 -and
            $r[0].permanent -and $r[0].periods -eq 1 -and $r[0].rooms -eq $b[0].rooms -and
            $r[0].arrival -eq $b[0].arrival -and $r[0].departure -eq $b[0].departure) {
            $expected = 'succeeded'
        } elseif (!$r.Count) {
            if ($b[0].status -eq 'Failed' -and $event -eq 'Failed') { $expected = 'failed' }
            if ($b[0].status -in 'Cancelled','Expired' -and !$event) { $expected = 'cancelled' }
            if ($b[0].status -in 'Cancelled','Expired' -and $event -eq 'Succeeded') { $expected = 'refunded' }
        }
    }
    $state = if ($p.Count -eq 1) { $p[0].status } else { 'missing/duplicate' }
    $assessment = if ($expected -and $state -eq $expected) { 'OK' }
        elseif ($state -eq 'created' -and $p[0].before_fix -and $expected -in 'succeeded','failed','cancelled') { 'Legacy' }
        elseif ($b.Count -eq 1 -and $b[0].status -in 'Created','AwaitingPayment','Reserved') { 'In progress' }
        else { 'Review' }
    [pscustomobject]@{Id=$id; Booking=($b.status -join ','); Intent=$state; Expected=$expected; Assessment=$assessment}
}
if ($Details) { $result | Format-Table -AutoSize }
$result | Group-Object Assessment,Expected | Select-Object Count,Name
if ($result.Assessment -contains 'Review') { throw 'Review unexpected terminal states or missing records.' }
