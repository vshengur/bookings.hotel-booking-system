# Hotel Booking PoC — End-to-end smoke test
# Usage: .\scripts\smoke-test.ps1 [-GatewayUrl http://localhost:8080]

param(
    [string]$GatewayUrl = "http://localhost:8080"
)

$ErrorActionPreference = "Stop"
$bookingId = [System.Guid]::NewGuid().ToString()
if (!$env:POC_ACCESS_TOKEN) { throw 'Set POC_ACCESS_TOKEN from Google Sign in' }
$auth = @{ Authorization = "Bearer $env:POC_ACCESS_TOKEN" }
$guestId = (Invoke-RestMethod -Uri "$GatewayUrl/api/auth/validate-token" -Headers $auth).claims.sub
$checkIn   = (Get-Date).AddDays(7).ToString("yyyy-MM-dd")
$checkOut  = (Get-Date).AddDays(10).ToString("yyyy-MM-dd")
$passed    = 0
$failed    = 0

function Step([string]$name, [scriptblock]$action) {
    Write-Host "`n[$name]" -ForegroundColor Cyan
    try {
        & $action
        Write-Host "  PASS" -ForegroundColor Green
        $script:passed++
    } catch {
        Write-Host "  FAIL: $_" -ForegroundColor Red
        $script:failed++
    }
}

function Invoke([string]$method, [string]$path, $body = $null) {
    $uri = "$GatewayUrl$path"
    $params = @{ Method = $method; Uri = $uri; ContentType = "application/json" }
    if ($path -ne "/payment/webhook") { $params.Headers = $auth }
    if ($body) { $params.Body = ($body | ConvertTo-Json -Depth 10) }
    Invoke-RestMethod @params
}

# ── Step 1: Gateway health ─────────────────────────────────────────────────
Step "1. Gateway health" {
    $r = Invoke GET "/healthz"
    if ($r -notmatch "OK") { throw "Unexpected health response: $r" }
}

# ── Step 2: Search rooms ───────────────────────────────────────────────────
$roomId = 0
Step "2. Search rooms" {
    $r = Invoke GET "/api/rooms/search?checkIn=${checkIn}T00:00:00Z&checkOut=${checkOut}T00:00:00Z&adults=2&children=0"
    if ($r.rooms.Count -eq 0) { throw "No rooms returned — add seed data first (see POC_RUNBOOK.md §6)" }
    $script:roomId = $r.rooms[0].id
    $rate = Invoke GET "/api/pricing/active" | ForEach-Object { $_ } | Where-Object roomId -eq $script:roomId | Select-Object -First 1
    if ($rate) {
        $quote = Invoke POST "/api/pricing/calculate" @{ roomId=$script:roomId; checkIn=$checkIn; checkOut=$checkOut }
        if ($quote.nightlyAmounts.Count -ne 3) { throw "Expected a price for each night" }
        $script:nightlyAmounts = $quote.nightlyAmounts
        $script:currency = $quote.currency
    } else {
        $amount = switch ($r.rooms[0].accommodation_type) { 'villa' { 350 } 'entire_accommodation' { 200 } default { 100 } }
        $script:nightlyAmounts = @($amount) * 3
        $script:currency = 'EUR'
    }
    Write-Host "  Found room id=$($script:roomId)"
}

# ── Step 3: Room availability ──────────────────────────────────────────────
Step "3. Room availability" {
    $r = Invoke GET "/api/rooms/$($script:roomId)/availability?checkIn=${checkIn}T00:00:00Z&checkOut=${checkOut}T00:00:00Z"
    if (-not $r.is_available) { throw "Room $($script:roomId) is not available for test dates" }
}

# ── Step 4: Create booking ─────────────────────────────────────────────────
Step "4. Create booking" {
    $body = @{
        bookingId = $bookingId
        guestId   = $guestId
        checkIn   = $checkIn
        checkOut  = $checkOut
        items     = @(@{
            roomId       = $script:roomId
            adults       = 2
            children     = 0
            nights       = 3
            pricePerNight = @{ amount = $script:nightlyAmounts[0]; currency = $script:currency }
            nightlyAmounts = $script:nightlyAmounts
        })
    }
    $r = Invoke POST "/api/booking" $body
    Write-Host "  bookingId=$($r.bookingId)"
}

# ── Step 5: Verify booking created ────────────────────────────────────────
Step "5. Booking status = Created or AwaitingPayment" {
    Start-Sleep -Seconds 2
    $r = Invoke GET "/api/booking/$bookingId"
    if ($r.status -notin @("Created", "AwaitingPayment")) {
        throw "Unexpected status after create: $($r.status)"
    }
    Write-Host "  status=$($r.status)"
}

# ── Step 6: Create payment intent ─────────────────────────────────────────
# The booking saga creates the intent asynchronously via RabbitMQ — retry until it appears.
Step "6. Create payment intent" {
    $intentId = $null
    for ($i = 0; $i -lt 20; $i++) {
        try {
            $r = Invoke POST "/payment/intent" @{ bookingId = $bookingId }
            $intentId = $r.intentId
            break
        } catch {
            if ($i -eq 19) { throw }
            Write-Host "  waiting for saga to create intent (attempt $($i+1)/20)…"
            Start-Sleep -Seconds 1
        }
    }
    Write-Host "  intentId=$intentId"
}

# ── Step 7: Simulate payment success ──────────────────────────────────────
Step "7. Simulate payment webhook (Succeeded)" {
    if ([string]::IsNullOrWhiteSpace($env:POC_WEBHOOK_SECRET)) { throw "Set POC_WEBHOOK_SECRET to the secret configured for payment-service" }
    $payload = @{ eventId = [Guid]::NewGuid().ToString(); bookingId = $bookingId; status = "Succeeded" } | ConvertTo-Json -Compress
    $bytes = [Text.Encoding]::UTF8.GetBytes($payload)
    $hmac = [Security.Cryptography.HMACSHA256]::new([Text.Encoding]::UTF8.GetBytes($env:POC_WEBHOOK_SECRET))
    try { $signature = [Convert]::ToHexString($hmac.ComputeHash($bytes)) } finally { $hmac.Dispose() }
    Invoke-RestMethod -Method POST -Uri "$GatewayUrl/payment/webhook" -ContentType 'application/json' -Headers @{ 'X-Signature' = $signature } -Body $bytes | Out-Null
}

# ── Step 8: Wait and verify booking advanced ───────────────────────────────
Step "8. Booking becomes Confirmed" {
    $final = @("Reserved", "Confirmed", "Failed", "Cancelled")
    for ($i = 0; $i -lt 30; $i++) {
        Start-Sleep -Seconds 2
        $r = Invoke GET "/api/booking/$bookingId"
        Write-Host "  poll $($i+1)/30: status=$($r.status)"
        if ($r.status -in $final -and $r.status -ne "Reserved") {
            if ($r.status -in @("Failed", "Cancelled")) {
                throw "Booking ended in failure state: $($r.status)"
            }
            Write-Host "  Final status: $($r.status)"
            return
        }
    }
    throw "Booking did not advance after 60s. Last status: $($r.status)"
}

Step "9. Confirmed room is unavailable" {
    $r = Invoke GET "/api/rooms/$($script:roomId)/availability?checkIn=${checkIn}T00:00:00Z&checkOut=${checkOut}T00:00:00Z"
    if ($r.is_available) { throw "Confirmed room is unexpectedly available" }
}

# ── Summary ────────────────────────────────────────────────────────────────
Write-Host "`n══════════════════════════════" -ForegroundColor White
Write-Host " Smoke test complete" -ForegroundColor White
Write-Host " PASSED: $passed   FAILED: $failed" -ForegroundColor $(if ($failed -eq 0) { "Green" } else { "Red" })
Write-Host "══════════════════════════════" -ForegroundColor White

if ($failed -gt 0) { exit 1 }
