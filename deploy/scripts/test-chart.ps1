#requires -Version 7.4
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$chart = Join-Path $PSScriptRoot '../local'
& "$PSScriptRoot/check-assets.ps1"
foreach ($file in Get-ChildItem $PSScriptRoot -Filter '*.ps1') {
    $errors = $null
    [void][System.Management.Automation.Language.Parser]::ParseFile($file.FullName, [ref]$null, [ref]$errors)
    if ($errors) { throw "$($file.Name) $errors" }
}
helm lint $chart
$render = @('template','hotel-booking',$chart,'--namespace','hotel-booking-local','--set-string','imageTag=baseline')
$base = (helm @render) -join "`n"
foreach ($days in 0,1,90,3650) {
    $manifest = if ($days -eq 0) { $base } else { (helm @render --set-string "notificationRetentionDays=$days") -join "`n" }
    $consumer = @($manifest -split '(?m)^---\s*\n' | Where-Object { $_ -match 'Retention__Days' })
    if ($consumer.Count -ne 1 -or $consumer[0] -notmatch '(?m)^  name: notification-service$' -or
        !$consumer[0].Contains('name: Retention__Days, value: "' + $days + '"')) {
        throw "Unexpected retention setting ($days)."
    }
}
foreach ($bad in '-1','01','3651','1.5','true','') {
    try { helm @render --set-string "notificationRetentionDays=$bad" 2>&1 | Out-Null }
    catch [System.Management.Automation.NativeCommandExitException] { continue }
    throw "Invalid retention accepted ($bad)."
}
foreach ($minutes in 1,15,1440) {
    $manifest = if ($minutes -eq 15) { $base } else { (helm @render --set-string "bookingHoldMinutes=$minutes") -join "`n" }
    $consumer = @($manifest -split '(?m)^---\s*\n' | Where-Object { $_ -match 'Booking__HoldMinutes' })
    if ($consumer.Count -ne 1 -or $consumer[0] -notmatch '(?m)^  name: bookings-service$' -or
        !$consumer[0].Contains('name: Booking__HoldMinutes, value: "' + $minutes + '"')) {
        throw "Incorrect hold duration in booking deployment ($minutes)."
    }
}
foreach ($bad in '0','-1','1441','1.5','abc','') {
    try { helm @render --set-string "bookingHoldMinutes=$bad" 2>&1 | Out-Null }
    catch [System.Management.Automation.NativeCommandExitException] { continue }
    throw "Invalid hold duration accepted ($bad)."
}
$storage = @($base -split '(?m)^---\s*\n' | Where-Object { $_ -match 'guest-profile-storage' })
if ($storage.Count -ne 1 -or $storage[0] -notmatch '(?m)^  name: guest-service$' -or
    $storage[0] -notmatch 'key: GUEST_PROFILE_KEY' -or $storage[0] -notmatch 'type: Recreate') {
    throw 'Only the guest-service Deployment should receive the profile encryption key.'
}
$keyConsumers = @($base -split '(?m)^---\s*\n' | Where-Object { $_ -match 'key: GUEST_SERVICE_KEY' })
$expectedConsumers = @('guest-service','notification-service','payment-service','bookings-service')
if ($keyConsumers.Count -ne $expectedConsumers.Count) { throw 'Unexpected guest lookup key distribution.' }
foreach ($service in $expectedConsumers) {
    if (!($keyConsumers -match "(?m)^  name: $service$")) { throw "Missing guest lookup key on $service." }
}
$legacyStage = (helm @render --set guestLookup=false) -join "`n"
if ([regex]::Matches($legacyStage,'key: GUEST_SERVICE_KEY').Count -ne 1) {
    throw 'Staging older clients must not require the guest key.'
}
$images = [regex]::Matches($base, 'image: "hotel-booking/([a-z-]+):baseline"')
if ($images.Count -ne 8 -or [regex]::Matches($base, '(?m)^kind: PersistentVolumeClaim$').Count -ne 9) {
    throw 'Expected eight applications and nine persistent volume claims.'
}
foreach ($match in $images) {
    $service = $match.Groups[1].Value
    $candidate = (helm @render --set-string "imageTags.$service=candidate") -join "`n"
    $expected = $base.Replace("hotel-booking/${service}:baseline", "hotel-booking/${service}:candidate")
    if ($candidate -cne $expected) { throw "Unexpected manifest difference for $service." }
}
foreach ($invalid in 'imageTags.unknown=build','imageTags.auth-service=bad/tag','imageTags.room-service=') {
    $PSNativeCommandUseErrorActionPreference = $false
    $diagnostic = helm @render --set-string $invalid 2>&1
    $PSNativeCommandUseErrorActionPreference = $true
    if (!$LASTEXITCODE -or "$diagnostic" -notmatch 'Unknown service in imageTags|Invalid image tag') {
        throw "Expected chart validation error for $invalid."
    }
}
Write-Host 'PASS isolated image overrides, invalid inputs and PowerShell syntax.'
