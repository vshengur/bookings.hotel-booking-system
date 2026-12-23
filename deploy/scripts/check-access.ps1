#requires -Version 7.4
param([switch]$CheckWebhookSignature, [switch]$CheckGuest, [switch]$CheckCatalogue)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$base = 'http://localhost:5174'
$request = @{ NoProxy=$true; TimeoutSec=10; MaximumRedirection=0; SkipHttpErrorCheck=$true }

$login = Invoke-RestMethod @request -Uri "$base/api/auth/login" -SessionVariable session
$url = [uri]$login.auth_url
$query = [System.Web.HttpUtility]::ParseQueryString($url.Query)
$cookie = $session.Cookies.GetCookies([uri]$base)['oauth_state']
if ($url.Scheme -ne 'https' -or $url.Host -ne 'accounts.google.com' -or
    !$query['client_id'] -or $query['redirect_uri'] -cne "$base/api/auth/callback" -or
    !$cookie.HttpOnly -or !$cookie.Value -or $cookie.Value -cne $query['state']) {
    throw 'Google OAuth URL, callback or state cookie mismatch.'
}
$result = Invoke-WebRequest @request -Uri "$base/api/auth/callback?state=wrong" -WebSession $session
if ($result.StatusCode -ne 400 -or ($result.Content | ConvertFrom-Json).error -ne 'Invalid OAuth state') {
    throw 'Expected rejection of a mismatched OAuth state.'
}
Write-Host 'PASS Google login URL, client ID, callback, state cookie and mismatched state rejection.'

if ($CheckCatalogue) {
    foreach ($suffix in 'managers','validate-catalogue','property-roles') {
        $response=Invoke-WebRequest @request -Uri "$base/api/auth/$suffix"
        if ($response.StatusCode -ne 401) { throw "GET /api/auth/$suffix expected 401." }
        Write-Host "PASS anonymous GET /api/auth/$suffix returned 401."
    }
    $response=Invoke-WebRequest @request -Method PUT -Uri "$base/api/auth/property-roles/0"
    if ($response.StatusCode -ne 401) { throw 'PUT property-roles expected 401.' }
    # Pace the additional checks within the local gateway's 10 requests/s budget.
    Start-Sleep -Seconds 1
    foreach ($route in 'GET /api/rooms/catalogue','POST /api/rooms/catalogue','POST /api/rooms/0/publish',
        'GET /api/rooms/catalogue/properties/0/managers','PUT /api/rooms/catalogue/properties/0/managers/0',
        'DELETE /api/rooms/catalogue/properties/0/managers/0','GET /api/rooms/catalogue/managers/0/properties',
        'PUT /api/rooms/catalogue/properties/0','PUT /api/rooms/catalogue/units/0',
        'GET /api/rooms/catalogue/properties/0/occupancy',
        'GET /api/rooms/catalogue/units/0/calendar','POST /api/rooms/catalogue/units/0/blocks',
        'DELETE /api/rooms/catalogue/units/0/blocks/0',
        'POST /api/pricing/room-price/batch','POST /api/pricing/room-price','PUT /api/pricing/room-price/0','PUT /api/pricing/room-price/0/calendar') {
        $method, $path = $route.Split(' ')
        $response = Invoke-WebRequest @request -Uri "$base$path" -Method $method
        if ($response.StatusCode -ne 403) { throw "$route expected 403, got $($response.StatusCode)" }
        Write-Host "PASS anonymous $route returned 403."
        Start-Sleep -Milliseconds 150
    }
}

if ($CheckGuest) {
    $anonymous = Invoke-WebRequest @request -Uri "$base/api/auth/me" -Method Delete -Body '{}' -ContentType 'application/json'
    if ($anonymous.StatusCode -ne 401) { throw 'Expected 401 for anonymous account deletion.' }
    Write-Host 'PASS anonymous DELETE /api/auth/me returned 401.'
    foreach ($route in 'GET /me','GET /me/consents/room-order','PUT /me/consents/room-order','GET /00000000-0000-0000-0000-000000000001','POST','PUT /me') {
        $method, $suffix = $route -split ' '
        $body = if ($method -ne 'GET') { @{Body='{}'; ContentType='application/json'} } else { @{} }
        $response = Invoke-WebRequest @request @body -Uri "$base/api/guests$suffix" -Method $method
        if ($response.StatusCode -ne 401) { throw "$method /api/guests$suffix expected 401, got $($response.StatusCode)." }
        Write-Host "PASS anonymous $method /api/guests$suffix returned 401."
    }
}

foreach ($path in '/api/bookings/properties/1/stays','/api/booking/notifications','/api/notifications/history','/api/notifications/preferences','/api/notifications/metrics') {
    $inbox = Invoke-WebRequest @request -Uri "$base$path"
    if ($inbox.StatusCode -ne 401) { throw "Expected private endpoint at $path." }
    Write-Host "PASS anonymous GET $path returned 401."
}
$pref = Invoke-WebRequest @request -Method Put -Uri "$base/api/notifications/preferences" -Body '{}' -ContentType 'application/json'
if ($pref.StatusCode -ne 401) { throw 'Expected private email preferences.' }
Write-Host 'PASS anonymous PUT /api/notifications/preferences returned 401.'
foreach ($path in '/api/bookings/properties/1/stays/00000000-0000-0000-0000-000000000001/check-in',
    '/api/bookings/properties/1/stays/00000000-0000-0000-0000-000000000001/check-out',
    '/hubs/booking/negotiate?negotiateVersion=1','/payment/intent','/payment/webhook',
    '/api/booking/notifications/00000000-0000-0000-0000-000000000001/read',
    '/api/notifications/00000000-0000-0000-0000-000000000001/read') {
    $response = Invoke-WebRequest @request -Uri "$base$path" -Method Post -Body '{}' -ContentType application/json
    if ($response.StatusCode -ne 401) { throw "$path expected 401, got $($response.StatusCode)." }
    Write-Host "PASS anonymous POST $path returned 401."
}

$upgrade = @{
    Upgrade='websocket'
    Connection='Upgrade'
    'Sec-WebSocket-Key'=[Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(16))
    'Sec-WebSocket-Version'='13'
}
foreach ($suffix in '', '?access_token=invalid-test-token') {
    $response = Invoke-WebRequest @request -Uri "$base/hubs/booking$suffix" -Headers $upgrade
    if ($response.StatusCode -ne 401) { throw "Expected rejected WebSocket upgrade, got $($response.StatusCode)." }
}
Write-Host 'PASS WebSocket upgrades without a valid token returned 401.'

if ($CheckWebhookSignature) {
    # Sign an empty object. Payment must validate its signature and reject the
    # missing event fields without creating a payment or publishing an event.
    $encoded = kubectl --context hotel-booking -n hotel-booking-local get secret booking-local-secrets -o 'jsonpath={.data.Psp__WebhookSecret}'
    if (!$encoded) { throw 'Missing local PSP signing key.' }
    $bytes = [Text.Encoding]::UTF8.GetBytes('{}')
    $mac = [Security.Cryptography.HMACSHA256]::HashData([Convert]::FromBase64String($encoded), $bytes)
    $headers = @{ 'X-Signature' = [Convert]::ToHexString($mac) }
    $response = Invoke-WebRequest @request -Uri "$base/payment/webhook" -Method Post -Body $bytes -Headers $headers -ContentType application/json
    if ($response.StatusCode -ne 400) { throw "Expected signed empty event to reach validation, got $($response.StatusCode)." }
    Write-Host 'PASS signed webhook without JWT reached event validation (400).'
}
