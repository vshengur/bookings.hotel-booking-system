#requires -Version 7.4
param([switch]$NoRestore)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$containers = [Collections.Generic.List[string]]::new()
$password = [guid]::NewGuid().ToString('N')
$previous = @{}
foreach ($name in 'NOTIFICATION_TEST_POSTGRES','BOOKING_TEST_POSTGRES','BOOKING_TEST_MONGO_URI','BOOKING_TEST_RABBIT_PORT','BOOKING_TEST_RABBIT_PASSWORD') {
    $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
}
function Start-TestService([int]$Port, [string[]]$Options) {
    $id = docker run --rm -d -p "127.0.0.1::$Port" @Options
    $containers.Add($id)
    return (docker port $id "$Port/tcp").Split(':')[-1]
}
try {
    $pgPort = Start-TestService 5432 @('-e','POSTGRES_DB=booking_concurrency_test','-e',"POSTGRES_PASSWORD=$password",'postgres:16-alpine')
    $mongoPort = Start-TestService 27017 @('mongo:6','--networkMessageCompressors','snappy,zlib')
    $env:BOOKING_TEST_RABBIT_PORT = Start-TestService 5672 @('--hostname','booking-test',
        '--health-cmd','rabbitmq-diagnostics -q check_running','--health-interval','6s',
        '--health-retries','12','-e','RABBITMQ_DEFAULT_USER=booking_test',
        '-e',"RABBITMQ_DEFAULT_PASS=$password",'rabbitmq:4.1-management')
    $env:BOOKING_TEST_RABBIT_PASSWORD = $password
    $env:BOOKING_TEST_POSTGRES = "Host=127.0.0.1;Port=$pgPort;Username=postgres;Password=$password;Database=booking_concurrency_test"
    $env:BOOKING_TEST_MONGO_URI = "mongodb://127.0.0.1:$mongoPort"
    $deadline = [datetime]::UtcNow.AddSeconds(90)
    while ((docker inspect --format '{{.State.Health.Status}}' $containers[2]) -ne 'healthy') {
        if ([datetime]::UtcNow -ge $deadline) { throw 'RabbitMQ did not become ready.' }
        Start-Sleep -Seconds 1
    }
    docker exec $containers[0] createdb -U postgres notification_test
    $env:NOTIFICATION_TEST_POSTGRES = $env:BOOKING_TEST_POSTGRES.Replace('booking_concurrency_test','notification_test')
    $options = @('-c','Release','--verbosity','minimal')
    if ($NoRestore) { $options += '--no-restore' }
    dotnet test "$PSScriptRoot/../../services/notification-service/tests" @options
    dotnet test "$PSScriptRoot/../../services/bookings-service/src/booking-service.sln" @options
    dotnet test "$PSScriptRoot/../../quality/arch-tests/BookingsService.ArchTests/BookingsService.ArchTests.csproj" @options
} finally {
    foreach ($name in $previous.Keys) { [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process') }
    foreach ($id in $containers) {
        try { docker stop $id | Out-Null } catch { Write-Warning "Check disposable test container $id" }
    }
}
