#Requires -Version 7.4
param(
    [Parameter(Mandatory)][ValidatePattern('^[\w.-]+$')][string]$Tag,
    [ValidatePattern('^[\w.-]+$')][string]$PaymentTag = $Tag,
    [ValidatePattern('^[\w.-]+$')][string]$GuestTag = $Tag,
    [ValidatePattern('^[\w.-]+$')][string]$NotificationTag = $Tag
)
# Standalone disposable services. No exposed ports, existing secrets, accounts or volumes.
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$network = 'erasure-' + [guid]::NewGuid().ToString('N')
$containers = [Collections.Generic.List[string]]::new()
$password = [guid]::NewGuid().ToString('N')
$key = [guid]::NewGuid().ToString('N')
$jwt = [guid]::NewGuid().ToString('N')
$owner = [guid]::NewGuid()
$booking = [guid]::NewGuid()
function Start-ErasureFixture([string]$AliasName, [string[]]$Options) {
    $id = docker run --pull never -d --network $network --network-alias $AliasName @Options
    $containers.Add($id)
    return $id
}
function Invoke-TestSql([string]$Database, [string]$Query) {
    $Query | docker exec -i $pg psql -XqAt -U postgres -v ON_ERROR_STOP=1 -d $Database
}
function Wait-ErasureFixture([string]$Name, [scriptblock]$Test) {
    $deadline = [datetime]::UtcNow.AddSeconds(90)
    do {
        if (& $Test) { return }
        Start-Sleep -Milliseconds 600
    } while ([datetime]::UtcNow -lt $deadline)
    throw "Timeout waiting for $Name"
}
function ConvertTo-TestBase64Url([byte[]]$Bytes) {
    [Convert]::ToBase64String($Bytes).TrimEnd('=').Replace('+','-').Replace('/','_')
}
function Test-ErasureRequest([string]$Method,[string]$Path,[int]$Expected,[string]$Body='',[switch]$Guest) {
    $service = if ($Guest) { 'guest-service' } else { 'auth-service' }
    $request = "$Method $Path HTTP/1.1`r`nHost: $service`r`nConnection: close`r`nAuthorization: Bearer $token`r`nContent-Type: application/json`r`nContent-Length: $($Body.Length)`r`n`r`n$Body"
    # Only the status line leaves the fixture. The ephemeral token travels over stdin.
    $line = $request | docker exec -i $pg bash -c 'exec 3<>/dev/tcp/"$1"/8080; cat >&3; head -1 <&3' _ $service
    if ($line -notlike "HTTP/1.1 $Expected *") { throw "Expected $Expected, received $line" }
    Write-Host "PASS $Method $Path $Expected"
}

$networkId = docker network create --internal $network
try {
    $pg = Start-ErasureFixture postgres @('-e',"POSTGRES_PASSWORD=$password",'postgres:16-alpine')
    $null = Start-ErasureFixture mongodb @('mongo:6')
    $broker = Start-ErasureFixture rabbitmq @('-e','RABBITMQ_DEFAULT_USER=booking','-e',"RABBITMQ_DEFAULT_PASS=$password",'rabbitmq:4.1-management')
    Wait-ErasureFixture 'PostgreSQL' {
        try { docker exec $pg pg_isready -h 127.0.0.1 -U postgres -q; return $true } catch { return $false }
    }
    foreach ($database in 'auth_test','guests','notifications','payment') {
        Invoke-TestSql postgres "CREATE DATABASE $database"
    }
    $profileKey = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    Invoke-TestSql guests (Get-Content "$PSScriptRoot/../../services/guest-service/migrations/001_guests.sql" -Raw)
    Invoke-TestSql guests "INSERT INTO guests(id,first_name,last_name,email,created_at,updated_at) VALUES ('$owner','Test','Guest','test@example.invalid',now(),now())"
    $null = Start-ErasureFixture guest-service @('-e',"GUEST_DATABASE_URL=postgres://postgres:${password}@postgres:5432/guests?sslmode=disable",
        '-e',"GUEST_PROFILE_KEY=$profileKey",'-e',"GUEST_SERVICE_KEY=$key","hotel-booking/guest-service:$GuestTag")
    $auth = Start-ErasureFixture auth-service @('-e','DB_HOST=postgres','-e','DB_NAME=auth_test','-e','DB_USER=postgres','-e','DB_PORT=5432',
        '-e',"DB_PASSWORD=$password",'-e',"JWT_SECRET=$jwt","hotel-booking/auth-service:$Tag")
    Wait-ErasureFixture 'auth schema' { (Invoke-TestSql auth_test "SELECT to_regclass('users') IS NOT NULL") -eq 't' }
    Wait-ErasureFixture 'auth listener' {
        try { docker exec $pg wget -qO- http://auth-service:8080/health *> $null; return $true } catch { return $false }
    }
    Invoke-TestSql auth_test "INSERT INTO users(user_id,email,role) VALUES ('$owner','test@example.invalid','')"
    $claims = @{sub="$owner";email='test@example.invalid';role='';exp=[DateTimeOffset]::UtcNow.AddMinutes(10).ToUnixTimeSeconds()} | ConvertTo-Json -Compress
    $header = ConvertTo-TestBase64Url ([Text.Encoding]::UTF8.GetBytes('{"alg":"HS256","typ":"JWT"}'))
    $unsigned = $header + '.' + (ConvertTo-TestBase64Url ([Text.Encoding]::UTF8.GetBytes($claims)))
    $signature = [Security.Cryptography.HMACSHA256]::HashData([Text.Encoding]::UTF8.GetBytes($jwt),[Text.Encoding]::UTF8.GetBytes($unsigned))
    $token = $unsigned + '.' + (ConvertTo-TestBase64Url $signature)
    Test-ErasureRequest GET /validate-token 200
    Wait-ErasureFixture 'RabbitMQ' {
        try { docker exec $broker rabbitmq-diagnostics -q check_running *> $null; return $true } catch { return $false }
    }
    $connection = "Host=postgres;Username=postgres;Password=$password;Database="
    $options = @('-e','RabbitMq__Host=rabbitmq','-e','RabbitMq__Username=booking','-e',"RabbitMq__Password=$password",
        '-e',"BOOKING_SERVICE_KEY=$key",'-e',"GUEST_SERVICE_KEY=$key")
    $bookings = Start-ErasureFixture bookings-service ($options + @('-e',"ConnectionStrings__Postgres=${connection}postgres",
        '-e','ConnectionStrings__Mongo=mongodb://mongodb','-e','PaymentService__Url=http://payment-service:80',
        '-e','ASPNETCORE_URLS=http://+:80',"hotel-booking/bookings-service:$Tag"))
    $null = Start-ErasureFixture payment-service ($options + @('-e',"ConnectionStrings__Db=${connection}payment",
        '-e','ASPNETCORE_URLS=http://+:80',"hotel-booking/payment-service:$PaymentTag"))
    $inbox = Start-ErasureFixture notification-service ($options + @('-e',"ConnectionStrings__Postgres=${connection}notifications",
        '-e','ASPNETCORE_URLS=http://+:8080','-e','Retention__Days=90',"hotel-booking/notification-service:$NotificationTag"))
    Wait-ErasureFixture 'service listeners' {
        try {
            docker exec $pg bash -ec 'for p in bookings-service/80 payment-service/80 notification-service/8080 guest-service/8080; do : >/dev/tcp/$p; done' 2>$null
            return $true
        } catch { return $false }
    }
    Test-ErasureRequest PUT /api/guests/me/consents/room-order 200 '{"version":1,"revision":0,"granted":true}' -Guest
    Test-ErasureRequest GET /api/guests/me/export 200 -Guest
    if ((Invoke-TestSql guests "SELECT count(*) FROM room_order_decisions WHERE owner='$owner'") -ne '1') {
        throw 'Consent was not recorded'
    }
    # Capture a stale copy while both the profile and grant still exist.
    docker exec $pg pg_dump -U postgres -Fc -f /tmp/before-erasure.dump guests
    Invoke-TestSql postgres "INSERT INTO bookings (id,guest_id,check_in_date,check_out_date,created_at_utc,status)
        VALUES ('$booking','$owner',current_date+2,current_date+3,now(),'Confirmed')"
    Invoke-TestSql payment "INSERT INTO payment_intents (id,booking_id,amount,currency,status,created_at) VALUES (gen_random_uuid(),'$booking',1234,'EUR','succeeded',now())"
    Invoke-TestSql notifications "INSERT INTO booking_notifications (id,booking_id,guest_id,status,check_in,check_out,created_at)
        VALUES (gen_random_uuid(),'$booking','$owner','Confirmed',current_date+2,current_date+3,now())"
    $body = '{"confirm":"DELETE"}'
    Test-ErasureRequest DELETE /me 409 $body
    Invoke-TestSql postgres "UPDATE bookings SET status='Cancelled' WHERE id='$booking'"
    Test-ErasureRequest DELETE /me 409 $body
    if ((Invoke-TestSql postgres "SELECT count(*) FROM bookings WHERE guest_id='$owner'") -ne '1') { throw 'Unexpected early unlink' }
    Invoke-TestSql payment "UPDATE payment_intents SET status='refunded' WHERE booking_id='$booking'"
    if ((Invoke-TestSql auth_test "SELECT count(*) FROM users WHERE retry_at IS NOT NULL") -ne '0') { throw 'Rejected request still queued' }
    # No unlink while Booking is unreachable. A failed attempt must only probe for a marker.
    docker stop -t 5 $bookings | Out-Null
    Test-ErasureRequest DELETE /me 503 $body
    docker start $bookings | Out-Null
    Wait-ErasureFixture 'verification without an unlink' {
        (Invoke-TestSql auth_test "SELECT count(*) FROM users WHERE user_id='$owner' AND retry_at IS NULL AND erasure_id=''") -eq '1'
    }
    if ((Invoke-TestSql postgres "SELECT count(*) FROM bookings WHERE guest_id='$owner'") -ne '1') { throw 'Worker initiated an unlink' }
    Test-ErasureRequest GET /validate-token 200
    docker stop -t 5 $inbox | Out-Null
    $oldBooking = [guid]::NewGuid()
    Invoke-TestSql notifications "WITH seeded AS (
        INSERT INTO booking_notifications(id,booking_id,guest_id,status,check_in,check_out,created_at)
        VALUES (gen_random_uuid(),'$oldBooking',gen_random_uuid(),'Expired',current_date-100,current_date-99,now()-interval '100 days')
        RETURNING id)
        INSERT INTO email_outbox(notice_id,sent_at,attempts) SELECT id,now()-interval '99 days',1 FROM seeded"
    Test-ErasureRequest DELETE /me 202 $body
    Test-ErasureRequest GET /validate-token 401
    if ((Invoke-TestSql auth_test "SELECT count(*) FROM users WHERE user_id='$owner' AND erasure_phase='cleanup' AND retry_at IS NOT NULL") -ne '1') { throw 'Missing durable cleanup job' }
    docker restart -t 0 $auth | Out-Null
    Wait-ErasureFixture 'automatic retry after Auth restart' {
        (Invoke-TestSql auth_test "SELECT count(*) FROM users WHERE user_id='$owner' AND attempts>=2") -eq '1'
    }
    docker start $inbox | Out-Null
    Wait-ErasureFixture 'notification restart' {
        try { docker exec $pg wget -qO- http://notification-service:8080/health *> $null; return $true } catch { return $false }
    }
    Wait-ErasureFixture 'automatic retention on startup' {
        (Invoke-TestSql notifications "SELECT count(*) FROM retired_notices WHERE notice_hash=notice_key('$oldBooking','Expired')") -eq '1'
    }
    if ((Invoke-TestSql notifications "SELECT count(*) FROM booking_notifications WHERE booking_id='$oldBooking'") -ne '0') { throw 'Expired notice retained' }
    if ((Invoke-TestSql notifications "SELECT sent FROM retired_mail_counts") -ne '1') { throw 'Delivery count lost' }
    Write-Host 'PASS automatic retention on startup with preserved mail counters.'
    Wait-ErasureFixture 'automatic cleanup without another DELETE' {
        (Invoke-TestSql auth_test "SELECT count(*) FROM users WHERE user_id='$owner'") -eq '0'
    }
    Test-ErasureRequest GET /validate-token 401
    foreach ($item in @(
        @{db='auth_test';sql="SELECT count(*) FROM users WHERE user_id='$owner'";want='0'},
        @{db='guests';sql="SELECT count(*) FROM guests WHERE id='$owner'";want='0'},
        @{db='guests';sql="SELECT count(*) FROM room_order_decisions WHERE owner='$owner'";want='0'},
        @{db='notifications';sql="SELECT count(*) FROM booking_notifications WHERE guest_id='$owner'";want='0'},
        @{db='postgres';sql="SELECT count(*) FROM bookings WHERE id='$booking' AND guest_id<>'$owner' AND status='Cancelled'";want='1'},
        @{db='payment';sql="SELECT count(*) FROM payment_intents WHERE booking_id='$booking' AND amount=1234 AND status='refunded'";want='1'}
    )) {
        if ((Invoke-TestSql $item.db $item.sql) -ne $item.want) { throw "Unexpected final state in $($item.db)" }
    }
    Write-Host 'PASS automatic erasure after Auth restart without another DELETE, session revoked, profile and inbox removed, booking unlinked and refund retained.'
    docker exec $pg createdb -U postgres guests_restored
    docker exec $pg pg_restore --exit-on-error -U postgres -d guests_restored /tmp/before-erasure.dump
    $counts = "SELECT (SELECT count(*) FROM guests WHERE id='$owner'),
        (SELECT count(*) FROM room_order_decisions WHERE owner='$owner'),
        (SELECT count(*) FROM closed_guests WHERE subject_hash=sha256(uuid_send('$owner'::uuid)))"
    if ((Invoke-TestSql guests_restored $counts) -ne '1|1|0') { throw 'Expected a pre-erasure snapshot' }
    Invoke-TestSql postgres "CREATE ROLE recovery_reader LOGIN PASSWORD '$password';
        GRANT SELECT (subject_hash) ON closed_guests TO recovery_reader"
    foreach ($attempt in 1..2) {
        docker run --rm --pull never --network $network -e "GUEST_PROFILE_KEY=$profileKey" `
            -e "GUEST_DATABASE_URL=postgres://postgres:${password}@postgres:5432/guests_restored?sslmode=disable" `
            -e "BOOKING_CLOSURES_URL=postgres://recovery_reader:${password}@postgres:5432/postgres?sslmode=disable" `
            "hotel-booking/guest-service:$GuestTag" reconcile-restore
        if ((Invoke-TestSql guests_restored $counts) -ne '0|0|1') { throw "Stale guest data on attempt $attempt" }
    }
    Write-Host 'PASS old Guest backup reconciled twice against Booking, profile and consent removed, closure retained.'
} finally {
    foreach ($container in $containers) { docker rm -fv $container | Out-Null }
    docker network rm $networkId | Out-Null
}
