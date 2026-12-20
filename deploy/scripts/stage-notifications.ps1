#requires -Version 7.4
param([Parameter(Mandatory)][ValidatePattern('^[a-zA-Z0-9_][a-zA-Z0-9_.-]{0,127}$')][string]$Tag)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$cluster = @('--context','hotel-booking','-n','hotel-booking-local')
$chart = Join-Path $PSScriptRoot '../local'
$yaml = (helm template hotel-booking $chart --namespace hotel-booking-local --set guestLookup=false --set-string "imageTags.notification-service=$Tag") -join "`n"
$objects = @($yaml -split '(?m)^---\s*\n' | Where-Object {
    $_ -match '(?m)^metadata:\s*(?:\{ )?name: (notification-db(-data)?|notification-service|mailpit)(\s*\}|$)'
})
if ($objects -match 'guest-internal-access') { throw 'Unexpected guest dependency in the notification staging manifests.' }
$names = @($objects -join "`n---`n" | kubectl @cluster create --dry-run=client -f - -o name)
$expected = @('persistentvolumeclaim/notification-db-data')
foreach ($name in 'mailpit','notification-db','notification-service') {
    $expected += "service/$name", "deployment.apps/$name"
}
if ($objects.Count -ne 7 -or (Compare-Object $expected $names)) { throw 'Unexpected manifests for notification staging.' }
for ($i=0; $i -lt $names.Count; $i++) {
    if (!(kubectl @cluster get $names[$i] --ignore-not-found -o name)) {
        $objects[$i] | kubectl @cluster create -f -
    }
}
foreach ($name in 'notification-db','notification-service','mailpit') {
    kubectl @cluster rollout status "deployment/$name" --timeout=150s
}
& "$PSScriptRoot/import-booking-inbox.ps1"
& "$PSScriptRoot/audit-notifications.ps1"
