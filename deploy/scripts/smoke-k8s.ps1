#requires -Version 7.4
param([string]$GatewayUrl = 'http://localhost:5174', [switch]$CancellationOnly, [switch]$FailureOnly)
$ErrorActionPreference = 'Stop'
if ($CancellationOnly -and $FailureOnly) { throw 'Choose one scenario.' }
if ($GatewayUrl -notmatch '^http://(localhost|127\.0\.0\.1):[0-9]{1,5}$') { throw 'Use a loopback port forward.' }
if (!$env:POC_ACCESS_TOKEN) { throw 'Set POC_ACCESS_TOKEN from Google Sign in on the Kubernetes UI.' }
$bookingId = [guid]::NewGuid().ToString()
$checkIn = (Get-Date).Date.AddDays(120).ToString('yyyy-MM-dd')
$checkOut = (Get-Date).Date.AddDays(122).ToString('yyyy-MM-dd')
function Request([string]$Method, [string]$Path, $Body = $null) {
    $requestArgs = @{ Method=$Method; Uri="$GatewayUrl$Path"; NoProxy=$true; TimeoutSec=10
        MaximumRedirection=0; Headers=@{Authorization="Bearer $env:POC_ACCESS_TOKEN"} }
    if ($null -ne $Body) { $requestArgs.ContentType = 'application/json'; $requestArgs.Body = $Body | ConvertTo-Json -Depth 10 -Compress }
    return Invoke-RestMethod @requestArgs
}
function Test-BookingNotice([string]$Status) {
    $inbox = '/api/booking/notifications'
    for ($i = 0; $i -lt 30; $i++) {
        $items = @((Request GET $inbox) | Where-Object { $_.bookingId -eq $bookingId -and $_.status -eq $Status })
        if ($items.Count) { break }
        Start-Sleep -Milliseconds 500
    }
    if ($items.Count -ne 1) { throw "Expected one $Status notification." }
    $noticeId = [guid]$items[0].id
    [void](Request POST "$inbox/$noticeId/read" @{})
    $updated = (Request GET $inbox) | Where-Object id -eq $noticeId
    if (!$updated.readAt) { throw 'Read receipt not persisted.' }
    Write-Host "PASS private notification and read receipt for $Status."
}
function Wait-Booking([string[]]$Expected) {
    for ($i = 0; $i -lt 30; $i++) {
        $booking = Request GET "/api/booking/$bookingId"
        Write-Host "Booking status: $($booking.status)"
        if ($booking.status -in $Expected) { return $booking }
        if ($booking.status -in @('Failed', 'Cancelled', 'Expired')) { throw "Unexpected terminal status: $($booking.status)" }
        Start-Sleep -Seconds 2
    }
    throw "Timed out waiting for status: $($Expected -join ', ')"
}
$guestId = (Request GET '/api/auth/validate-token').claims.sub
if (!$guestId -or [guid]$guestId -eq [guid]::Empty) { throw 'Missing guest ID in the validated session.' }
$hub = Request POST '/hubs/booking/negotiate?negotiateVersion=1'
if (!$hub.connectionToken) { throw 'SignalR negotiation failed.' }
Write-Host "Isolated test: booking=$bookingId dates=$checkIn/$checkOut"
$hotels = Request GET '/api/hotels'
if (-not $hotels.hotels.Count) { throw 'Hotel catalogue is empty.' }
$search = Request GET "/api/rooms/search?checkIn=${checkIn}T00:00:00Z&checkOut=${checkOut}T00:00:00Z&adults=2&children=0&pageSize=100"
$room = $search.rooms | Where-Object { $_.hotel.name -and $_.is_active } | Select-Object -First 1
if (-not $room) { throw 'No bookable accommodation found.' }
Write-Host "Selected: $($room.hotel.name), room $($room.room_number), id=$($room.id)"
$availabilityPath = "/api/rooms/$($room.id)/availability?checkIn=${checkIn}T00:00:00Z&checkOut=${checkOut}T00:00:00Z"
if (-not (Request GET $availabilityPath).is_available) { throw 'Selected accommodation is unavailable.' }
function New-SmokeBooking {
    $item = @{ roomId=$room.id; adults=2; children=0; nights=2 }
    $rate = (Request GET '/api/pricing/active') | Where-Object roomId -eq $room.id | Select-Object -First 1
    if ($rate) {
        $quote = Request POST '/api/pricing/calculate' @{roomId=$room.id;checkIn=$checkIn;checkOut=$checkOut}
        $item.pricePerNight = @{amount=$quote.nightlyAmounts[0]; currency=$quote.currency}
        $item.nightlyAmounts = $quote.nightlyAmounts
    } else {
        # Same local test rates as useNightlyRate.ts and the bookings service.
        $amount = switch ($room.accommodation_type) { 'villa' {350} 'entire_accommodation' {200} default {100} }
        $item.pricePerNight = @{amount=$amount; currency='EUR'}
    }
    return @{ bookingId=$bookingId; guestId=$guestId; checkIn=$checkIn; checkOut=$checkOut; items=@($item) }
}
$body = New-SmokeBooking
if ($FailureOnly) {
    [void](Request POST '/api/booking' $body)
    [void](Wait-Booking @('AwaitingPayment'))
    $intent = $null
    for ($i = 0; $i -lt 20; $i++) {
        try { $intent = Request POST '/payment/intent' @{ bookingId=$bookingId }; if ($intent.status -eq 'created') { break } } catch { }
        Start-Sleep -Seconds 2
    }
    if ($intent.status -ne 'created') { throw 'Payment intent was not ready.' }
    try { [void](Request POST "/payment/simulate/${bookingId}?scenario=bank_unavailable" @{}); throw 'Expected bank connection error.' }
    catch { if ([int]$_.Exception.Response.StatusCode -ne 503) { throw } }
    if ((Request GET "/api/booking/$bookingId").status -ne 'AwaitingPayment') { throw 'Connection failure should remain retryable.' }
    [void](Request POST "/payment/simulate/${bookingId}?scenario=insufficient_funds" @{})
    [void](Wait-Booking @('Failed'))
    Test-BookingNotice Failed
    for ($i = 0; $i -lt 20; $i++) {
        if ((Request GET $availabilityPath).is_available) { Write-Host "PASS: bank connection error is retryable; declined payment failed and released the room. Test booking: $bookingId"; exit 0 }
        Start-Sleep -Seconds 2
    }
    throw 'Failed booking did not release the room.'
}
if (-not $CancellationOnly) {
$created = Request POST '/api/booking' $body
if ($created.bookingId -ne $bookingId) { throw 'Unexpected booking id.' }
Write-Host 'Booking created.'
if ((Request GET $availabilityPath).is_available) { throw 'The booking did not acquire the room.' }
[void](Wait-Booking @('AwaitingPayment'))
$intent = $null
for ($i=0; $i -lt 20; $i++) {
    try { $intent = Request POST '/payment/intent' @{ bookingId=$bookingId }; if ($intent.intentId -and $intent.status -eq 'created') { break } } catch { }
    Start-Sleep -Seconds 2
}
if (-not $intent.intentId -or $intent.status -ne 'created') { throw 'Payment intent was not ready.' }
Write-Host 'Payment intent created.'
[void](Request POST "/payment/simulate/${bookingId}?scenario=success" @{})
[void](Wait-Booking @('Confirmed'))
Test-BookingNotice Confirmed
if ((Request GET $availabilityPath).is_available) { throw 'Confirmed booking did not keep the room unavailable.' }
$bookings = Request GET "/api/bookings?guestId=$guestId&page=1&pageSize=20"
if (-not ($bookings | Where-Object { $_.id -eq $bookingId })) { throw 'Booking missing from guest history.' }
Write-Host 'PASS: catalogue, search, availability, booking, hold, payment, confirmation and guest history.'
Write-Host "Test booking remains confirmed for audit: $bookingId (guest $guestId, room $($room.id), $checkIn to $checkOut)."
}

# Exercise cancellation on a second booking while it is awaiting payment.
$bookingId = [guid]::NewGuid().ToString()
$checkIn = (Get-Date).Date.AddDays(130).ToString('yyyy-MM-dd')
$checkOut = (Get-Date).Date.AddDays(132).ToString('yyyy-MM-dd')
$availabilityPath = "/api/rooms/$($room.id)/availability?checkIn=${checkIn}T00:00:00Z&checkOut=${checkOut}T00:00:00Z"
if (-not (Request GET $availabilityPath).is_available) { throw 'Room unavailable for cancellation test.' }
$body = New-SmokeBooking
[void](Request POST '/api/booking' $body)
Write-Host "Cancellation test booking: $bookingId"
[void](Wait-Booking @('AwaitingPayment'))
[void](Request POST "/api/booking/$bookingId/cancel" @{ reason='Automated Kubernetes smoke test' })
[void](Wait-Booking @('Cancelled'))
Test-BookingNotice Cancelled
for ($i = 0; $i -lt 20; $i++) {
    if ((Request GET $availabilityPath).is_available) { Write-Host 'PASS: cancellation released the room.'; exit 0 }
    Start-Sleep -Seconds 2
}
throw 'Cancelled booking did not release the room.'
