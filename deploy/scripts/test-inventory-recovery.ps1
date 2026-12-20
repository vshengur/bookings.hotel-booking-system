#Requires -Version 7.3
param(
    [Parameter(Mandatory)][ValidatePattern('^[\w.-]+$')][string]$BookingsTag,
    [Parameter(Mandatory)][ValidatePattern('^[\w.-]+$')][string]$RoomTag,
    [ValidatePattern('^[\w.-]+$')][string]$NotificationTag = $BookingsTag,
    [ValidatePattern('^[\w.-]+$')][string]$GuestTag = $BookingsTag
)
# Run against the current Docker daemon. No published ports, shared volumes or live services.
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$network = 'booking-recovery-' + [guid]::NewGuid().ToString('N')
$password = [guid]::NewGuid().ToString('N')
$key = [guid]::NewGuid().ToString('N')
$containers = [Collections.Generic.List[string]]::new()

function Start-Fixture([string]$AliasName, [string[]]$Options) {
    $id = docker run --pull never -d --network $network --network-alias $AliasName @Options
    $containers.Add($id)
    return $id
}
function Invoke-FixtureSql([string]$Query, [string]$Database = 'postgres') {
    $Query | docker exec -i $pg psql -XqAt -U postgres -v ON_ERROR_STOP=1 -d $Database
}
function Wait-ForCondition([string]$Name, [scriptblock]$Test, [int]$TimeoutSeconds = 60) {
    $deadline = [datetime]::UtcNow.AddSeconds($TimeoutSeconds)
    do {
        if (& $Test) { return }
        Start-Sleep -Milliseconds 600
    } while ([datetime]::UtcNow -lt $deadline)
    throw "Timeout waiting for $Name"
}
function Test-Inventory([string]$Target) {
    $result = Invoke-FixtureSql "SELECT count(*), count(*) FILTER (WHERE reserved_until IS NULL AND status='reserved')
        FROM room_availabilities WHERE booking_reference='$bookingId'" room_service_db
    if ($Target -eq 'Confirmed') { return $result -eq '1|1' }
    return $result -eq '0|0'
}
function Test-Restart([string]$Initial, [string]$Target) {
    $confirmation = "SELECT coalesce(confirmed_at_utc::text, '-') FROM bookings WHERE id='$bookingId'"
    $before = Invoke-FixtureSql $confirmation
    # Hold the local status write after the real HTTP call, inside this disposable database only.
    Invoke-FixtureSql @"
        CREATE TRIGGER pause_status BEFORE UPDATE OF status ON bookings
            FOR EACH ROW EXECUTE FUNCTION pause_status();
        INSERT INTO pending_inventory_transitions (booking_id, target, reason, retry_at, pms_number)
            VALUES ('$bookingId', '$Target', 'Recovery test', now(),
                    CASE WHEN '$Target'='Confirmed' THEN 'PMS-recovery-42' END);
"@
    $paused = "FROM pg_stat_activity WHERE datname=current_database() AND wait_event='PgSleep' AND query ILIKE '%UPDATE bookings%'"
    Wait-ForCondition "$Target after inventory call" {
        (Invoke-FixtureSql "SELECT count(*) $paused") -eq '1' -and (Test-Inventory $Target)
    }
    docker kill $app | Out-Null
    # The disconnected server backend may still be in pg_sleep.
    Invoke-FixtureSql "SELECT pg_terminate_backend(pid) $paused" | Out-Null
    Invoke-FixtureSql 'DROP TRIGGER pause_status ON bookings'
    $state = "SELECT b.status, coalesce(p.target,'-') FROM bookings b LEFT JOIN pending_inventory_transitions p
        ON p.booking_id=b.id WHERE b.id='$bookingId'"
    if ((Invoke-FixtureSql $state) -ne "$Initial|$Target") { throw 'Unexpected state after kill' }
    if ((Invoke-FixtureSql $confirmation) -ne $before) { throw 'Uncommitted confirmation timestamp persisted' }
    $notices = "SELECT count(*) FROM outbox_message WHERE message_type LIKE '%:BookingStatusChangedV1%'
        AND body LIKE '%$bookingId%' AND body LIKE '%$Target%'"
    if ((Invoke-FixtureSql $notices) -ne '0') { throw 'Uncommitted status produced a notification' }
    docker start $app | Out-Null
    Wait-ForCondition "$Target after restart" { (Invoke-FixtureSql $state) -eq "$Target|-" }
    $after = Invoke-FixtureSql $confirmation
    if ($Target -eq 'Confirmed') {
        if ($before -ne '-' -or $after -eq '-') { throw 'Missing recovered confirmation timestamp' }
    } elseif ($before -ne $after) { throw "Confirmation timestamp changed on $Target" }
    if (!(Test-Inventory $Target)) { throw "Wrong inventory after $Target" }
    $script:total++
    Wait-ForCondition "queued event $Target" {
        $queues = docker exec $broker rabbitmqctl -q list_queues name messages_ready
        return [bool]($queues -match "^booking-status-notifications-v1\s+$script:total$")
    }
    Write-Host "PASS $Initial -> $Target after SIGKILL with notification-service offline, one queued event"
}

$networkId = docker network create --internal $network
try {
    $pg = Start-Fixture postgres @('-e',"POSTGRES_PASSWORD=$password",'postgres:16-alpine')
    $null = Start-Fixture mongodb @('mongo:6','--networkMessageCompressors','snappy,zlib')
    $broker = Start-Fixture rabbitmq @('-e','RABBITMQ_DEFAULT_USER=booking','-e',"RABBITMQ_DEFAULT_PASS=$password",'rabbitmq:4.1-management')
    Wait-ForCondition 'PostgreSQL' {
        try { docker exec $pg pg_isready -h 127.0.0.1 -U postgres -q; return $true } catch { return $false }
    }
    Invoke-FixtureSql 'CREATE DATABASE room_service_db'
    $migrations = Get-ChildItem "$PSScriptRoot/../../services/room-service/migrations/*.sql" | Sort-Object Name
    Invoke-FixtureSql (($migrations | Get-Content -Raw) -join [Environment]::NewLine) room_service_db
    $roomId = Invoke-FixtureSql 'SELECT min(id) FROM rooms' room_service_db
    $room = Start-Fixture room-service @('-e','DB_HOST=postgres','-e',"DB_PASSWORD=$password",
        '-e',"BOOKING_SERVICE_KEY=$key","hotel-booking/room-service:$RoomTag")
    Wait-ForCondition 'RabbitMQ' {
        try { docker exec $broker rabbitmq-diagnostics -q check_running *> $null; return $true } catch { return $false }
    }
    $app = Start-Fixture bookings @('-e',"ConnectionStrings__Postgres=Host=postgres;Username=postgres;Password=$password;Database=postgres",
        '-e','ConnectionStrings__Mongo=mongodb://mongodb','-e','ConnectionStrings__RabbitMQ=amqp://rabbitmq',
        '-e','RabbitMq__Username=booking','-e',"RabbitMq__Password=$password",'-e','RoomService__Url=http://room-service:8083',
        '-e',"BOOKING_SERVICE_KEY=$key",'-e','ASPNETCORE_URLS=http://+:80',"hotel-booking/bookings-service:$BookingsTag")
    Wait-ForCondition 'booking migrations' {
        (Invoke-FixtureSql "SELECT EXISTS (SELECT FROM information_schema.columns WHERE table_name='pending_inventory_transitions' AND column_name='pms_number')") -eq 't'
    }
    Invoke-FixtureSql @'
        CREATE FUNCTION pause_status() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN PERFORM pg_sleep(90); RETURN NEW; END $$;
'@
    $script:total = 0
    foreach ($target in 'Confirmed','Failed','Expired') {
        $bookingId = [guid]::NewGuid()
        $initial = if ($target -eq 'Confirmed') { 'Reserved' } else { 'AwaitingPayment' }
        Invoke-FixtureSql @"
        INSERT INTO room_availabilities (room_id,booking_reference,check_in_date,check_out_date,status,reserved_until)
            VALUES ($roomId,'$bookingId',current_date+7,current_date+8,'reserved',now()+interval '15 minutes');
"@ room_service_db
        Invoke-FixtureSql @"
        INSERT INTO bookings (id,guest_id,check_in_date,check_out_date,created_at_utc,status)
            VALUES ('$bookingId',gen_random_uuid(),current_date+7,current_date+8,now(),'$initial');
        INSERT INTO booking_line_items (id,booking_id,room_id,adults,children,nights,ppn_amount,ppn_currency)
            VALUES (gen_random_uuid(),'$bookingId',$roomId,1,0,1,100,'USD');
"@
        Test-Restart $initial $target
        if ($target -eq 'Confirmed') { Test-Restart Confirmed Cancelled }
    }
    Invoke-FixtureSql 'CREATE DATABASE notifications'
    Invoke-FixtureSql 'CREATE DATABASE guests'
    $guestKey = [guid]::NewGuid().ToString('N')
    $consumer = Start-Fixture notification-service @('-e',"ConnectionStrings__Postgres=Host=postgres;Username=postgres;Password=$password;Database=notifications",
        '-e',"GUEST_SERVICE_KEY=$guestKey",
        '-e',"RabbitMq__Password=$password",'-e','Mailpit__Enabled=true',"hotel-booking/notification-service:$NotificationTag")
    Wait-ForCondition 'notification migrations' {
        (Invoke-FixtureSql "SELECT to_regclass('email_outbox') IS NOT NULL" notifications) -eq 't'
    }
    Wait-ForCondition 'guest lookup scheduled for retry without SMTP attempts' {
        (Invoke-FixtureSql "SELECT count(*) FROM email_outbox WHERE guest_lookup='unavailable' AND lookup_failures=1 AND attempts=0 AND retry_at>now()" notifications) -eq '4'
    }
    # Seed the old schema before startup and require the new service to migrate it.
    Invoke-FixtureSql (Get-Content "$PSScriptRoot/../../services/guest-service/migrations/001_guests.sql" -Raw) guests
    $guestId = Invoke-FixtureSql "SELECT guest_id FROM booking_notifications WHERE status='Confirmed'" notifications
    Invoke-FixtureSql "INSERT INTO guests(id,first_name,last_name,email,created_at,updated_at)
        VALUES ('$guestId','Test','Guest','private@example.invalid',now(),now())" guests
    $profileKey = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    $null = Start-Fixture guest-service @('-e',"GUEST_DATABASE_URL=postgres://postgres:${password}@postgres:5432/guests?sslmode=disable",
        '-e',"GUEST_PROFILE_KEY=$profileKey",'-e',"GUEST_SERVICE_KEY=$guestKey","hotel-booking/guest-service:$GuestTag")
    Wait-ForCondition 'guest migrations' {
        (Invoke-FixtureSql "SELECT to_regclass('guest_storage') IS NOT NULL" guests) -eq 't'
    }
    if ((Invoke-FixtureSql "SELECT count(*) FROM guests WHERE id='$guestId' AND octet_length(payload)>28" guests) -ne '1') {
        throw 'Missing encrypted profile after migration.'
    }
    # The migration finishes before the guest listeners are ready. Verify both
    # from the fixture network before bringing the scheduled retries forward.
    Wait-ForCondition 'guest HTTP and gRPC listeners' {
        try {
            docker exec $pg bash -c 'wget -qO- http://guest-service:8080/health && : >/dev/tcp/guest-service/9090' 2>$null
            return $true
        } catch { return $false }
    }
    # Advance the isolated retry clock after verifying the real one-minute delay was scheduled.
    Invoke-FixtureSql 'UPDATE email_outbox SET retry_at=now()' notifications
    # A cached gRPC connection failure can schedule another full minute of backoff.
    Wait-ForCondition 'delivery retry while SMTP is down' -TimeoutSeconds 100 -Test {
        (Invoke-FixtureSql "SELECT count(*) FROM email_outbox WHERE attempts>0 AND sent_at IS NULL" notifications) -eq '4'
    }
    $mailpit = Start-Fixture mailpit @('axllent/mailpit:v1.27.8')
    Wait-ForCondition 'delivery to Mailpit' {
        (Invoke-FixtureSql "SELECT count(*) FROM email_outbox WHERE sent_at IS NOT NULL" notifications) -eq '4'
    }
    $counts = Invoke-FixtureSql 'SELECT count(*), count(DISTINCT status) FROM booking_notifications' notifications
    if ($counts -ne '4|4') { throw 'Missing or duplicate notification' }
    $lookups = Invoke-FixtureSql "SELECT count(*) FILTER (WHERE guest_lookup='found'),count(*) FILTER (WHERE guest_lookup='missing') FROM email_outbox" notifications
    if ($lookups -ne '2|2') { throw 'Expected two messages for one known guest and two for missing profiles.' }
    $messages = docker exec $pg wget -qO- http://mailpit:8025/api/v1/messages | ConvertFrom-Json
    if ($messages.total -ne 4 -or @($messages.messages.To | Where-Object Address -notlike '*@guest.test').Count) {
        throw 'Unexpected Mailpit messages'
    }
    foreach ($message in $messages.messages) {
        $mail = docker exec $pg wget -qO- "http://mailpit:8025/api/v1/message/$($message.ID)" | ConvertFrom-Json
        if (($mail | ConvertTo-Json -Depth 12).Contains('private@example.invalid')) { throw 'Guest email leaked to Mailpit.' }
        if ($mail.Subject -eq 'Booking confirmed') {
            if (!$mail.HTML.Contains('Confirmation number: PMS-recovery-42')) { throw 'PMS number lost on restart' }
        } elseif ($mail.HTML.Contains('PMS-recovery-42')) { throw 'Unexpected PMS number in a different email' }
    }
    if (@($messages.messages | Where-Object Subject -eq 'Booking confirmed').Count -ne 1) {
        throw 'Expected one confirmation email after recovery'
    }
    Write-Host 'PASS gRPC retry, two resolved and two missing profiles, four synthetic emails after SMTP retry, PMS number only in confirmation.'
} catch {
    if ($consumer) {
        try {
            Invoke-FixtureSql 'SELECT guest_lookup,lookup_failures,attempts,last_error,count(*) FROM email_outbox GROUP BY 1,2,3,4' notifications | Out-Host
        } catch { Write-Warning 'Could not inspect the fixture outbox.' }
    }
    throw
} finally {
    foreach ($container in $containers) { docker rm -fv $container | Out-Null }
    docker network rm $networkId | Out-Null
}
