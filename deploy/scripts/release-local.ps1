#requires -Version 7.4
[CmdletBinding(DefaultParameterSetName='Build')]
param(
    [Parameter(Mandatory, ParameterSetName='Retention')][ValidatePattern('^(0|[1-9][0-9]{0,3})$')][string]$RetentionDays,
    [Parameter(Mandatory, ParameterSetName='Hold')][ValidateRange(1,1440)][int]$HoldMinutes,
    [Parameter(Mandatory, ParameterSetName='Check')][switch]$CheckOnly,
    [Parameter(ParameterSetName='Build')]
    [Parameter(Mandatory, ParameterSetName='Prepared')]
    [ValidatePattern('^[a-zA-Z0-9_][a-zA-Z0-9_.-]{0,127}$')]
    [string]$Tag = (Get-Date -AsUTC -Format "'poc-'yyyyMMdd-HHmmss"),
    [Parameter(ParameterSetName='Chart')][ValidatePattern('^[a-zA-Z0-9_][a-zA-Z0-9_.-]{0,127}$')][string]$InboxTag,
    [Parameter(ParameterSetName='Chart')][ValidatePattern('^[a-zA-Z0-9_][a-zA-Z0-9_.-]{0,127}$')][string]$GuestTag,
    [Parameter(ParameterSetName='Chart')][ValidatePattern('^[a-zA-Z0-9_][a-zA-Z0-9_.-]{0,127}$')][string]$ProfileTag,
    [Parameter(Mandatory, ParameterSetName='Chart')][ValidatePattern('^([0-9a-f]{40}|0\.[456789]\.0)$')][string]$ChartRevision,
    [Parameter(ParameterSetName='Prepared')]
    [Parameter(ParameterSetName='Build')][string[]]$Services = @(),
    [Parameter(Mandatory, ParameterSetName='Prepared')][switch]$UseExisting,
    [Parameter(Mandatory, ParameterSetName='Rollback')][ValidateRange(0, [int]::MaxValue)][int]$RollbackId,
    [Parameter(ParameterSetName='Rollback')][switch]$PreviewRollback,
    [Parameter(ParameterSetName='Build')]
    [Parameter(ParameterSetName='Chart')]
    [Parameter(ParameterSetName='Prepared')][switch]$Rehearse
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$profileName = 'hotel-booking'
$namespace = 'hotel-booking-local'
$baseApps = @('auth-service','room-service','pricing-service','payment-service','bookings-service','booking-frontend')
$argo = @('--context', $profileName, '-n', 'argocd')
$workload = @('--context', $profileName, '-n', $namespace)
$rollback = $PSCmdlet.ParameterSetName -eq 'Rollback'
$gitRepo = 'https://github.com/vshengur/bookings.hotel-booking-system.git'
$helmRepos = @{
    '0.9.0' = 'http://booking-chart-0-9-0.argocd.svc.cluster.local'
    '0.8.0' = 'http://booking-chart-0-8-0.argocd.svc.cluster.local'
    '0.4.0' = 'http://booking-chart-0-4-0.argocd.svc.cluster.local'
    '0.5.0' = 'http://booking-chart-0-5-0.argocd.svc.cluster.local'
    '0.7.0' = 'http://booking-chart-0-7-0.argocd.svc.cluster.local'
    '0.6.0' = 'http://booking-chart-0-6-0.argocd.svc.cluster.local'
}
$privateCharts = @('0.5.0','0.6.0','0.7.0','0.8.0','0.9.0')

function Test-ReleaseSource($Source) {
    if ($Source.helm.releaseName -cne $profileName -or
        ($Source.PSObject.Properties.Name | Where-Object { $_ -cnotin 'repoURL','path','chart','targetRevision','helm' }) -or
        ($Source.helm.PSObject.Properties.Name | Where-Object { $_ -cnotin 'parameters','releaseName' })) { return $false }
    if ($Source.repoURL -ceq $gitRepo) {
        return !$Source.chart -and $Source.path -ceq 'deploy/local' -and $Source.targetRevision -cmatch '^[a-f0-9]{40}$'
    }
    return !$Source.path -and $helmRepos.ContainsKey($Source.targetRevision) -and
        $Source.repoURL -ceq $helmRepos[$Source.targetRevision] -and $Source.chart -ceq $namespace
}

function Get-LocalApplication {
    kubectl @argo get application $namespace -o json | ConvertFrom-Json
}

function Get-ReleaseApps($Source) {
    $baseApps
    if ($Source.targetRevision -notin @($legacyChart, $perServiceChart)) { 'notification-service' }
    if ($Source.targetRevision -notin @($legacyChart, $perServiceChart, $inboxChart)) { 'guest-service' }
}

function Get-VolumeIds {
    $claims = (kubectl @workload get pvc -o json | ConvertFrom-Json).items
    $expected = @('auth-db','bookings-db','payment-db','pricing-db','room-db','rabbitmq','mongodb') | ForEach-Object { "$_-data" }
    if ('notification-db-data' -in $claims.metadata.name) { $expected += 'notification-db-data' }
    if ('guest-db-data' -in $claims.metadata.name) { $expected += 'guest-db-data' }
    if ((Compare-Object $expected $claims.metadata.name) -or @($claims | Where-Object { $_.status.phase -ne 'Bound' }).Count) {
        throw 'Expected all local database volumes to be Bound.'
    }
    ($claims.metadata.uid | Sort-Object) -join ','
}

function Get-ImageIds($Source) {
    $apps = @(Get-ReleaseApps $Source)
    $tags = @{}
    $hasPeriod = $false
    $hasRetention = $false
    foreach ($param in $Source.helm.parameters) {
        if ($param.name -ceq 'notificationRetentionDays') {
            if ($hasRetention -or $Source.targetRevision -notin '0.8.0','0.9.0' -or
                $param.value -notmatch '^(0|[1-9][0-9]{0,3})$' -or [int]$param.value -gt 3650) {
                throw 'Invalid or duplicate notificationRetentionDays for this chart.'
            }
            $hasRetention = $true
            continue
        }
        if ($param.name -ceq 'bookingHoldMinutes') {
            if ($hasPeriod -or $Source.targetRevision -notin '0.7.0','0.8.0','0.9.0' -or
                $param.value -notmatch '^[1-9][0-9]{0,3}$' -or [int]$param.value -gt 1440) {
                throw 'Invalid or duplicate bookingHoldMinutes for this chart.'
            }
            $hasPeriod = $true
            continue
        }
        if ($param.value -cnotmatch '^[a-zA-Z0-9_][a-zA-Z0-9_.-]{0,127}$' -or $tags.ContainsKey($param.name) -or
            ($param.name -cne 'imageTag' -and $param.name -cnotin ($apps | ForEach-Object { "imageTags.$_" }))) {
            throw "Invalid or duplicate parameter $($param.name)."
        }
        $tags[$param.name] = $param.value
    }
    if (!$tags.imageTag) { throw 'Missing imageTag.' }
    if ($tags.Count -gt 1 -and $Source.targetRevision -eq $legacyChart) { throw 'Chart 0.1.0 cannot apply service overrides.' }
    $refs = @($apps | ForEach-Object { "hotel-booking/$_`:$($tags["imageTags.$_"] ?? $tags.imageTag)" })
    $ids = @(docker exec $profileName docker image inspect --format '{{.Id}}' @refs)
    if ($ids.Count -ne $refs.Count) { throw "Incomplete image set." }
    if ('guest-service' -in $apps) {
        $guestRef = $refs | Where-Object { $_ -like 'hotel-booking/guest-service:*' }
        $labels = docker exec $profileName docker image inspect --format '{{json .Config.Labels}}' $guestRef | ConvertFrom-Json
        $version = $labels.'org.hotel-booking.guest-storage' ?? '1'
        $expected = if ($Source.targetRevision -in $privateCharts) { '2' } else { '1' }
        if ($version -ne $expected) { throw "Incompatible guest storage version for $guestRef. Expected v$expected." }
    }
    $images = @{}
    for ($i = 0; $i -lt $refs.Count; $i++) { $images[$refs[$i]] = "docker://$($ids[$i])" }
    $images
}

function Test-ReleaseState($Images) {
    if ((Get-VolumeIds) -ne $originalVolumes) { throw 'PVC identity changed.' }
    $pods = (kubectl @workload get pods -o json | ConvertFrom-Json).items
    $apps = @($Images.Keys | ForEach-Object { ($_ -split '[:/]')[1] })
    if ('notification-service' -in $apps -and !(kubectl @workload get pvc notification-db-data -o name)) {
        throw 'Missing notification database volume.'
    }
    if ('guest-service' -in $apps -and !(kubectl @workload get pvc guest-db-data -o name)) {
        throw 'Missing guest database volume.'
    }
    foreach ($name in $apps) {
        $active = @($pods | Where-Object { !$_.metadata.deletionTimestamp -and $_.metadata.labels.app -eq $name })
        if ($active.Count -ne 1) { throw "Expected one active pod for $name." }
        $ref = $active[0].spec.containers[0].image
        $container = $active[0].status.containerStatuses[0]
        if (!$container.ready -or !$ref.StartsWith("hotel-booking/${name}:") -or
            !$Images.ContainsKey($ref) -or $container.imageID -cne $Images[$ref]) {
            throw "Unexpected running image or readiness for $name ($ref)."
        }
    }
    # Run the checks through the same nginx routes as the UI, independent of port forwards.
    $probe = @'
for path in / /api/hotels /api/pricing/active /api/bookings; do
    wget -S -O /dev/null "http://127.0.0.1$path" 2>&1 | awk '/^  HTTP\// { print $2 }'
done
for path in /hubs/booking/negotiate /payment/intent /payment/webhook; do
    wget -S -O /dev/null --header='Content-Type: application/json' --post-data='{}' "http://127.0.0.1$path" 2>&1 | awk '/^  HTTP\// { print $2 }'
done
'@
    # Endpoint updates can briefly lag readiness after a rollout. Retry transient
    # upstream failures only. An unexpected access decision fails immediately.
    $expected = @('200','200','200','401','401','401','401')
    if ('notification-service' -in $apps) {
        $probe += "`n" + @'
for path in /api/booking/notifications /api/notifications/history /api/notifications/preferences /api/notifications/metrics; do
    wget -S -O /dev/null "http://127.0.0.1$path" 2>&1 | awk '/^  HTTP\// { print $2 }'
done
wget -S -O /dev/null http://notification-service:8080/health 2>&1 | awk '/^  HTTP\// { print $2 }'
'@
        $expected += @('401','401','401','401','200')
    }
    if ('guest-service' -in $apps) {
        $probe += "`n" + @'
wget -S -O /dev/null http://guest-service:8080/health 2>&1 | awk '/^  HTTP\// { print $2 }'
wget -S -O /dev/null http://127.0.0.1/api/guests/me 2>&1 | awk '/^  HTTP\// { print $2 }'
'@
        $expected += @('200','401')
    }
    for ($attempt = 1; $attempt -le 8; $attempt++) {
        $codes = @(kubectl @workload exec deploy/booking-frontend -- sh -c ($probe.Replace("`r", '')))
        if (($codes -join ',') -eq ($expected -join ',')) { break }
        if ($attempt -eq 8 -or $codes.Count -ne $expected.Count) { throw "Unexpected HTTP statuses $codes." }
        for ($i = 0; $i -lt $expected.Count; $i++) {
            if ($codes[$i] -notin @($expected[$i], '502', '503', '504')) { throw "Unexpected HTTP statuses $codes." }
        }
        Write-Host "Waiting for upstream endpoints ($codes)."
        Start-Sleep -Seconds 2
    }
    Write-Host "Verified $($apps.Count) image IDs, stable PVCs and HTTP statuses $codes."
}

function Get-ReleaseKey($Source) {
    $params = $Source.helm.parameters | Sort-Object name | ForEach-Object { "$($_.name)=$($_.value)" }
    "$($Source.repoURL) $($Source.path)$($Source.chart) $($Source.targetRevision) $($params -join ',')"
}

function Start-ReleaseSync($Application, $Source) {
    # Argo also updates generation while reconciling status. Compare desired state and
    # history after slow builds/probes, then guard the actual write with resourceVersion.
    $fresh = Get-LocalApplication
    $previousId = $Application.status.history[-1].id
    if ($fresh.operation -or $fresh.spec.syncPolicy.automated -or
        $fresh.metadata.uid -ne $Application.metadata.uid -or $fresh.status.history[-1].id -ne $previousId -or
        ($fresh.spec | ConvertTo-Json -Depth 20 -Compress) -cne ($Application.spec | ConvertTo-Json -Depth 20 -Compress)) {
        throw 'Application or release history changed during preparation.'
    }
    $version = Get-ReleaseKey $Source
    $sync = @{revision=$source.targetRevision; source=$source; prune=$false; syncOptions=$Application.spec.syncPolicy.syncOptions}
    # Update desired state and enqueue one operation atomically. Reject concurrent changes.
    $patch = @(
        @{op='test'; path='/metadata/resourceVersion'; value=$fresh.metadata.resourceVersion}
        @{op='replace'; path='/spec/source'; value=$Source}
        @{op='add'; path='/operation'; value=@{sync=$sync}}
    ) | ConvertTo-Json -Depth 20 -Compress
    Write-Host "Syncing $Version via Argo CD. Previous history ID $previousId."
    try {
        kubectl @argo patch application $namespace --type=json -p $patch | Out-Host
    } catch {
        $after = Get-LocalApplication
        if ($after.metadata.resourceVersion -eq $fresh.metadata.resourceVersion -or
            $after.operation -or (Get-ReleaseKey $after.spec.source) -ceq $Version) { throw }
        Write-Warning "Concurrent refresh from $($fresh.metadata.resourceVersion) to $($after.metadata.resourceVersion)."
        return $false
    }
    return $true
}

function Sync-Release($Application, $Source) {
    $previousId = $Application.status.history[-1].id
    $Version = Get-ReleaseKey $Source
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        if (Start-ReleaseSync $Application $Source) { break }
        if ($attempt -eq 3) { throw 'Application kept changing during sync.' }
        Start-Sleep -Seconds 2
    }
    $deadline = (Get-Date).AddMinutes(5)
    do {
        Start-Sleep -Seconds 3
        $current = Get-LocalApplication
        $status = $current.status
        if ((Get-ReleaseKey $current.spec.source) -cne $Version) { throw 'Release changed during sync.' }
        if ($current.operation) { continue }
        if ($status.operationState.phase -in 'Failed','Error') { throw $status.operationState.message }
        $last = $status.history[-1]
        if ($status.operationState.phase -eq 'Succeeded' -and $last.id -gt $previousId -and
            (Get-ReleaseKey $last.source) -ceq $Version -and $last.revision -eq $source.targetRevision -and
            $status.sync.status -eq 'Synced' -and $status.health.status -eq 'Healthy') {
            Write-Host "Argo CD history $($last.id) $Version Synced Healthy."
            return $current
        }
    } while ((Get-Date) -lt $deadline)
    throw "Timeout for $Version. Check Argo CD before retrying."
}

$app = Get-LocalApplication
$source = $app.spec.source
if ($app.spec.destination.namespace -ne $namespace -or $app.spec.destination.server -ne 'https://kubernetes.default.svc' -or
    $app.spec.sources -or !(Test-ReleaseSource $source) -or $app.operation -or $app.spec.syncPolicy.automated) {
    throw 'Expected the idle local manual Argo CD application with a pinned chart.'
}
$legacyChart = '2201986a96a5793b5ff1323b2ae401692aac0a52'
$perServiceChart = '41685685f0998ea3122a86fbf4e0011e589b7e3f'
$inboxChart = 'e6d93651c27bb71508227de2eacc6d220cef04bf'
$apps = @(Get-ReleaseApps $source)
$originalVolumes = Get-VolumeIds
$target = $source | ConvertTo-Json -Depth 20 | ConvertFrom-Json
if ($rollback) {
    $entry = $app.status.history | Where-Object id -eq $RollbackId
    if (!$entry -or !(Test-ReleaseSource $entry.source) -or $entry.revision -cne $entry.source.targetRevision) {
        throw "History $RollbackId does not match the local pinned chart."
    }
    $target = $entry.source
} else {
    if ($app.status.sync.status -ne 'Synced' -or $app.status.health.status -ne 'Healthy' -or
        $app.status.history[-1].revision -ne $source.targetRevision -or $app.status.sync.revision -ne $source.targetRevision -or
        (Get-ReleaseKey $app.status.history[-1].source) -cne (Get-ReleaseKey $source)) {
        throw 'Start from a healthy, synchronized release.'
    }
    $originalImages = Get-ImageIds $source
    Test-ReleaseState $originalImages
    if ($CheckOnly) { return }
    if ($PSCmdlet.ParameterSetName -eq 'Retention') {
        if ($source.targetRevision -notin '0.8.0','0.9.0' -or [int]$RetentionDays -gt 3650) {
            throw 'Retention requires chart 0.8.0 and a value between 0 and 3650.'
        }
        $target.helm.parameters = @($source.helm.parameters | Where-Object name -ne 'notificationRetentionDays')
        if ($RetentionDays -ne '0') {
            $target.helm.parameters += [pscustomobject]@{name='notificationRetentionDays'; value=$RetentionDays; forceString=$true}
        }
    } elseif ($HoldMinutes) {
        if ($source.targetRevision -notin '0.7.0','0.8.0','0.9.0') { throw 'Upgrade to chart 0.7.0 or later before setting the hold period.' }
        $target.helm.parameters = @($source.helm.parameters | Where-Object name -ne 'bookingHoldMinutes')
        if ($HoldMinutes -ne 15) {
            $target.helm.parameters += [pscustomobject]@{name='bookingHoldMinutes'; value="$HoldMinutes"; forceString=$true}
        }
    } elseif ($ChartRevision) {
        if ($helmRepos.ContainsKey($ChartRevision)) {
            $target = [pscustomobject]@{repoURL=$helmRepos[$ChartRevision]; chart=$namespace; targetRevision=$ChartRevision; helm=$target.helm}
        } else {
            $target = [pscustomobject]@{repoURL=$gitRepo; path='deploy/local'; targetRevision=$ChartRevision; helm=$target.helm}
        }
        if ($ProfileTag -and !$GuestTag) { throw 'Use -ProfileTag with -GuestTag for the profile rollout.' }
        if ($GuestTag) {
            if ($InboxTag -or $Rehearse -or 'guest-service' -notin (Get-ReleaseApps $target) -or
                !(kubectl @workload get pvc guest-db-data --ignore-not-found -o name)) {
                throw 'Stage guest-service before upgrading the guest chart.'
            }
            $changes = @([pscustomobject]@{name='imageTags.guest-service'; value=$GuestTag; forceString=$true})
            if ($ProfileTag) {
                foreach ($service in 'booking-frontend','notification-service') {
                    $changes += [pscustomobject]@{name="imageTags.$service"; value=$ProfileTag; forceString=$true}
                }
            }
            $target.helm.parameters = @($source.helm.parameters | Where-Object name -notin $changes.name) + $changes
        }
        if ($InboxTag) {
            if ($Rehearse -or 'notification-service' -notin (Get-ReleaseApps $target)) {
                throw 'Inbox migration requires chart 0.3 or later without rehearsal.'
            }
            $pair = @('imageTags.bookings-service','imageTags.notification-service')
            $target.helm.parameters = @($source.helm.parameters | Where-Object name -notin $pair) +
                @($pair | ForEach-Object { [pscustomobject]@{name=$_; value=$InboxTag; forceString=$true} })
        }
    } else {
        if ('notification-service' -notin $apps -and (!$Services.Count -or 'bookings-service' -in $Services)) {
            throw 'Upgrade the chart and bookings-service together with -ChartRevision and -InboxTag.'
        }
        if ($Services.Count) {
            if ($source.targetRevision -eq $legacyChart) { throw 'Update to chart 0.2.0 before selecting services.' }
            $overrides = @($Services | Sort-Object -Unique | ForEach-Object {
                if ($_ -cnotin $apps) { throw "Unknown service $_." }
                [pscustomobject]@{name="imageTags.$_"; value=$Tag; forceString=$true}
            })
            $target.helm.parameters = @($source.helm.parameters | Where-Object name -notin $overrides.name) + $overrides
        } else {
            $target.helm.parameters = @([pscustomobject]@{name='imageTag'; value=$Tag; forceString=$true}) +
                @($source.helm.parameters | Where-Object name -in 'bookingHoldMinutes','notificationRetentionDays')
        }
        if (!$UseExisting) {
            if ($Tag -ceq 'local') { throw 'Use an immutable release tag.' }
            & "$PSScriptRoot/build-images.ps1" -Profile $profileName -Tag $Tag -Services $Services | Out-Host
        }
    }
}
if (!(Test-ReleaseSource $target)) { throw 'Unsupported chart source.' }
if ($target.targetRevision -in $privateCharts -and $source.targetRevision -notin $privateCharts) {
    if (!$GuestTag -or $Rehearse -or !(kubectl @workload get secret guest-profile-storage --ignore-not-found -o name)) {
        throw 'Create the storage key and select a compatible -GuestTag for the one-way chart upgrade.'
    }
}
if ('guest-service' -in $apps -and $target.targetRevision -notin $privateCharts) {
    $private = kubectl @workload exec deploy/guest-db -- psql -XqAt -U postgres -d guests -c "SELECT to_regclass('guest_storage') IS NOT NULL"
    if ($private -ne 'f') { throw 'Encrypted profiles require chart 0.5.0 or later. A legacy image rollback would break profile access.' }
}
if ((Get-ReleaseKey $target) -ceq (Get-ReleaseKey $source)) { throw 'Target release is already selected.' }
if ('guest-service' -notin $apps -and 'guest-service' -in (Get-ReleaseApps $target) -and !$GuestTag -and !$rollback) {
    throw 'Stage the guest service and specify -GuestTag for this upgrade.'
}
if ('notification-service' -notin $apps -and 'notification-service' -in (Get-ReleaseApps $target) -and !$InboxTag -and !$rollback) {
    throw 'Use -InboxTag to select compatible booking and notification images.'
}
$images = Get-ImageIds $target
if ($PreviewRollback) {
    $patch = @(
        @{op='test'; path='/metadata/resourceVersion'; value=$app.metadata.resourceVersion}
        @{op='replace'; path='/spec/source'; value=$target}
    ) | ConvertTo-Json -Depth 20 -Compress
    $preview = kubectl @argo patch application $namespace --type=json -p $patch --dry-run=server -o json | ConvertFrom-Json
    if ((Get-ReleaseKey $preview.spec.source) -cne (Get-ReleaseKey $target)) { throw 'Unexpected rollback preview.' }
    Write-Host "PASS server dry-run for history $RollbackId, $($images.Count) images present. No sync requested."
    return
}
if ($InboxTag) { & "$PSScriptRoot/import-booking-inbox.ps1" }
$updated = Sync-Release $app $target
try {
    Test-ReleaseState $images
    if ($InboxTag) { & "$PSScriptRoot/import-booking-inbox.ps1" }
} finally {
    if ($Rehearse) {
        $null = Sync-Release $updated $source
        Test-ReleaseState $originalImages
    }
}
