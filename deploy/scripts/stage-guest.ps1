#requires -Version 7.4
param([Parameter(Mandatory)][ValidatePattern('^[a-zA-Z0-9_][a-zA-Z0-9_.-]{0,127}$')][string]$Tag)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$cluster = @('--context','hotel-booking','-n','hotel-booking-local')
$chart = Join-Path $PSScriptRoot '../local'
$ref = "hotel-booking/guest-service:$Tag"
$image = docker exec hotel-booking docker image inspect --format '{{.Id}}' $ref
$yaml = (helm template hotel-booking $chart --namespace hotel-booking-local --set-string "imageTags.guest-service=$Tag") -join "`n"
$objects = @($yaml -split '(?m)^---\s*\n' | Where-Object {
    $_ -match '(?m)^metadata:\s*(?:\{ )?name: (guest-db(-data)?|guest-service)(\s*\}|$)'
})
$names = @($objects -join "`n---`n" | kubectl @cluster create --dry-run=client -f - -o name)
$expected = @('persistentvolumeclaim/guest-db-data','service/guest-db','deployment.apps/guest-db',
              'service/guest-service','deployment.apps/guest-service')
if ($objects.Count -ne 5 -or (Compare-Object $expected $names)) { throw 'Unexpected guest manifests.' }
& "$PSScriptRoot/create-guest-secret.ps1"
foreach ($name in $expected) {
    if (!(kubectl @cluster get $name --ignore-not-found -o name)) {
        $objects[$names.IndexOf($name)] | kubectl @cluster create -f -
    }
    if ($name.StartsWith('deployment.')) { kubectl @cluster rollout status $name --timeout=150s }
}
$pod = (kubectl @cluster get pods -l app=guest-service -o json | ConvertFrom-Json).items
if ($pod.Count -ne 1 -or $pod[0].status.containerStatuses[0].imageID -ne "docker://$image") {
    throw 'The running guest image differs from the expected image.'
}
$probe = @'
for path in /health /metrics /api/guests/me /api/guests/00000000-0000-0000-0000-000000000001; do
    wget -S -O /dev/null "http://guest-service:8080$path" 2>&1 | awk '/^  HTTP\// { print $2 }'
done
'@
$codes = @(kubectl @cluster exec deploy/booking-frontend -- sh -c ($probe.Replace("`r",'')))
if (($codes -join ',') -ne '200,200,401,401') { throw "Unexpected guest responses $codes" }
Write-Host "PASS $ref, health, metrics and anonymous guest routes."
