param(
    [ValidatePattern('^[a-zA-Z0-9_][a-zA-Z0-9_.-]{0,127}$')][string]$Tag = 'local',
    [string]$Profile = 'hotel-booking',
    [string[]]$Services = @(),
    [ValidatePattern('^[a-zA-Z0-9_][a-zA-Z0-9_.-]{0,127}$')][string]$BaseTag
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
function Run-Checked([string]$Command, [string[]]$Arguments) {
    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Command failed with exit code $LASTEXITCODE" }
}
$images = @(
    @{ Name='guest-service'; Context='services/guest-service'; Dockerfile='services/guest-service/Dockerfile' },
    @{ Name='auth-service'; Context='services/auth-service'; Dockerfile='services/auth-service/Dockerfile' },
    @{ Name='room-service'; Context='services/room-service'; Dockerfile='services/room-service/Dockerfile' },
    @{ Name='pricing-service'; Context='services/pricing-service'; Dockerfile='services/pricing-service/Dockerfile' },
    @{ Name='payment-service'; Context='.'; Dockerfile='services/payment-service/src/PaymentService.API/Dockerfile' },
    @{ Name='bookings-service'; Context='.'; Dockerfile='services/bookings-service/Dockerfile' },
    @{ Name='notification-service'; Context='.'; Dockerfile='services/notification-service/Dockerfile' },
    @{ Name='booking-frontend'; Context='frontend/booking-frontend'; Dockerfile='frontend/booking-frontend/Dockerfile' }
)
if ($Services.Count -gt 0) {
    $unknown = @($Services | Where-Object { $_ -notin $images.Name })
    if ($unknown.Count -gt 0) { throw "Unknown services: $($unknown -join ', ')" }
    if (!$BaseTag) { $images = @($images | Where-Object { $_.Name -in $Services }) }
}
if ($Tag -ceq $BaseTag) { throw 'A release requires a new tag.' }
$profilesJson = minikube profile list -o json
if ($LASTEXITCODE -ne 0) { throw 'Could not read Minikube profiles.' }
$profileConfig = ($profilesJson | ConvertFrom-Json).valid | Where-Object { $_.Name -eq $Profile } | Select-Object -First 1
if ($null -eq $profileConfig -or $profileConfig.Config.Driver -ne 'docker') {
    throw "Profile '$Profile' must use the Docker driver for direct image builds."
}
$dockerEnv = @(minikube -p $Profile docker-env --shell powershell)
if ($LASTEXITCODE -ne 0) { throw "Could not obtain Docker settings for profile '$Profile'. Is it running?" }
$environmentNames = @('DOCKER_HOST', 'DOCKER_TLS_VERIFY', 'DOCKER_CERT_PATH', 'MINIKUBE_ACTIVE_DOCKERD', 'DOCKER_CONTEXT')
$previousEnvironment = @{}
foreach ($name in $environmentNames) { $previousEnvironment[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
try {
    # Docker context takes precedence over DOCKER_HOST; use the selected Minikube daemon.
    [Environment]::SetEnvironmentVariable('DOCKER_CONTEXT', $null, 'Process')
    foreach ($line in $dockerEnv) {
        if ($line -match '^\$Env:(DOCKER_HOST|DOCKER_TLS_VERIFY|DOCKER_CERT_PATH|MINIKUBE_ACTIVE_DOCKERD) = "(.*)"$') {
            [Environment]::SetEnvironmentVariable($Matches[1], $Matches[2], 'Process')
        }
    }
    if ([Environment]::GetEnvironmentVariable('MINIKUBE_ACTIVE_DOCKERD', 'Process') -ne $Profile -or -not [Environment]::GetEnvironmentVariable('DOCKER_HOST', 'Process')) {
        throw "Minikube returned incomplete Docker settings for '$Profile'."
    }
    # Keep previous images available for rollback, including service-specific tags.
    if ($BaseTag -or $Tag -cne 'local') {
        $existing = @(Run-Checked 'docker' @('image', 'ls', '--format', '{{.Repository}}:{{.Tag}}'))
        foreach ($image in $images) {
            if ("hotel-booking/$($image.Name):$Tag" -cin $existing) {
                throw "Tag $Tag already exists for $($image.Name). Choose a fresh tag."
            }
        }
    }
    foreach ($image in $images) {
        $reference = "hotel-booking/$($image.Name):$Tag"
        if ($Services.Count -gt 0 -and $image.Name -notin $Services) {
            Run-Checked 'docker' @('tag', "hotel-booking/$($image.Name):$BaseTag", $reference)
        } else {
            Run-Checked 'docker' @('build', '--label', "org.opencontainers.image.version=$Tag", '-t', $reference, '-f', (Join-Path $root $image.Dockerfile), (Join-Path $root $image.Context))
        }
        Write-Host "$reference $(Run-Checked 'docker' @('image', 'inspect', '--format', '{{.Id}}', $reference))"
    }
} finally {
    foreach ($name in $environmentNames) { [Environment]::SetEnvironmentVariable($name, $previousEnvironment[$name], 'Process') }
}
