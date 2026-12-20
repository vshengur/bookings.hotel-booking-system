#requires -Version 7.4
param([switch]$Preview)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$previous = $env:GUEST_TEST_DATABASE_URL
$previousAuth = $env:AUTH_TEST_DATABASE_URL
$previousPreview = $env:GUEST_UI_PREVIEW
$previousGateway = $env:VITE_GATEWAY_URL
$password = [guid]::NewGuid().ToString('N')
$container = docker run --rm -d -p '127.0.0.1::5432' -e POSTGRES_DB=guest_test -e "POSTGRES_PASSWORD=$password" postgres:16-alpine
try {
    $port = (docker port $container 5432/tcp).Split(':')[-1]
    $env:GUEST_TEST_DATABASE_URL = "postgres://postgres:${password}@127.0.0.1:${port}/guest_test?sslmode=disable"
    $deadline = [datetime]::UtcNow.AddSeconds(60)
    while ($true) {
        try { docker exec $container pg_isready -q -h 127.0.0.1 -U postgres; break }
        catch {
            if ([datetime]::UtcNow -gt $deadline) { throw }
            Start-Sleep -Milliseconds 500
        }
    }
    $service = Join-Path $PSScriptRoot '../../services/guest-service'
    go -C $service vet ./...
    if ($Preview) {
        $env:VITE_GATEWAY_URL = ''
        $frontend = (Resolve-Path (Join-Path $PSScriptRoot '../../frontend/booking-frontend')).Path
        npm --prefix $frontend run build
        $marker = New-TemporaryFile
        $env:GUEST_UI_PREVIEW = $marker.FullName
        Write-Host "To stop early, remove only this temporary file: $marker"
        go -C $service test -v -count=1 -timeout 12m -run '^TestProfilePreview$'
    } else {
        go -C $service test -v -count=1 -skip '^(TestProfilePreview|TestRestoredProfiles)$' ./...
        docker exec $container createdb -U postgres auth_test
        $env:AUTH_TEST_DATABASE_URL = $env:GUEST_TEST_DATABASE_URL.Replace('/guest_test?', '/auth_test?')
        $auth = Join-Path $PSScriptRoot '../../services/auth-service'
        go -C $auth vet ./...
        go -C $auth test -count=1 ./...
        # Keep the dump and the restored database inside this disposable container.
        docker exec $container pg_dump -U postgres -Fc -f /tmp/guest.dump guest_test
        docker exec $container createdb -U postgres guest_restored
        docker exec $container pg_restore -U postgres --exit-on-error -d guest_restored /tmp/guest.dump
        docker exec $container createdb -U postgres booking_recovery_test
        $env:GUEST_TEST_DATABASE_URL = $env:GUEST_TEST_DATABASE_URL.Replace('/guest_test?', '/guest_restored?')
        go -C $service test -v -count=1 -run '^TestRestoredProfiles$' .
    }
} finally {
    if ($Preview -and $marker -and (Test-Path -LiteralPath $marker.FullName)) { Remove-Item -LiteralPath $marker.FullName }
    [Environment]::SetEnvironmentVariable('AUTH_TEST_DATABASE_URL',$previousAuth,'Process')
    [Environment]::SetEnvironmentVariable('GUEST_UI_PREVIEW',$previousPreview,'Process')
    [Environment]::SetEnvironmentVariable('VITE_GATEWAY_URL',$previousGateway,'Process')
    [Environment]::SetEnvironmentVariable('GUEST_TEST_DATABASE_URL',$previous,'Process')
    docker stop $container | Out-Null
}
