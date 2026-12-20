#requires -Version 7.4
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$cluster = @('--context','hotel-booking','-n','hotel-booking-local')
$deadline = [datetime]::UtcNow.AddSeconds(70)
do {
    $pods = @((kubectl @cluster get pods -l app=guest-service -o json | ConvertFrom-Json).items |
        Where-Object { !$_.metadata.deletionTimestamp -and $_.status.containerStatuses[0].ready })
    $services = @(kubectl @cluster exec deploy/booking-frontend -- wget -qO- 'http://consul:8500/v1/health/service/guest-service?passing=true' | ConvertFrom-Json)
    if ($pods.Count -gt 0 -and $services.Count -eq $pods.Count) {
        $missing = foreach ($pod in $pods) {
            $id = "guest-service-$($pod.metadata.name)"
            $entry = $services | Where-Object { $_.Service.ID -ceq $id }
            $check = $entry.Checks | Where-Object { $_.ServiceID -ceq $id -and $_.Status -ceq 'passing' }
            if (!$check -or $entry.Service.Address -cne $pod.status.podIP -or $entry.Service.Port -ne 8080) { $id }
        }
        if (!$missing) {
            Write-Host "PASS Consul reports $($pods.Count) healthy guest-service pod(s) on port 8080."
            return
        }
    }
    Start-Sleep -Seconds 3
} while ([datetime]::UtcNow -lt $deadline)
throw 'Guest Service registrations and passing health checks do not match the running pods.'
