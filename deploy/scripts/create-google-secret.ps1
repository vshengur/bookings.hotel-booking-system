# Create only, never overwrite existing credentials.
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$settings = docker compose -f (Join-Path $root 'docker-compose.poc.yml') config --format json auth-service | ConvertFrom-Json
if ($LASTEXITCODE) { throw 'Compose configuration unavailable' }
$auth = $settings.services.'auth-service'.environment
if (!$auth.GOOGLE_CLIENT_ID -or !$auth.GOOGLE_CLIENT_SECRET) { throw 'Google credentials missing in Compose' }
@{
    apiVersion = 'v1'
    kind = 'Secret'
    metadata = @{name='booking-google-oauth'}
    stringData = @{GOOGLE_CLIENT_ID=$auth.GOOGLE_CLIENT_ID; GOOGLE_CLIENT_SECRET=$auth.GOOGLE_CLIENT_SECRET}
} | ConvertTo-Json -Compress | kubectl --context hotel-booking -n hotel-booking-local create -f -
if ($LASTEXITCODE) { throw 'Google secret was not created' }
