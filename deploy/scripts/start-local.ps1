#Requires -Version 7.4
[CmdletBinding()]
param([switch]$SkipArgoUI)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$profileName = 'hotel-booking'
$namespace = 'hotel-booking-local'

# Возобновляем настроенный профиль. Новую установку без секретов и образов не создаём.
docker version --format '{{.Server.Version}}' | Out-Null
$profiles = minikube profile list -o json | ConvertFrom-Json
$cluster = $profiles.valid | Where-Object Name -eq $profileName
if (!$cluster -or $cluster.Config.Driver -ne 'docker') {
    throw "Expected the existing $profileName Docker profile. See deploy/README.md."
}
$state = & {
    $PSNativeCommandUseErrorActionPreference = $false
    minikube status -p $profileName --output json | ConvertFrom-Json
}
if ($state.Host -ne 'Running' -or $state.Kubelet -ne 'Running' -or $state.APIServer -ne 'Running') {
    minikube start -p $profileName
}
$kube = @('--context', $profileName)
kubectl @kube -n $namespace wait --for=condition=Available deployment --all --timeout=8m
kubectl @kube -n argocd wait --for=condition=Available deployment/argocd-server --timeout=3m
$deadline = [datetime]::UtcNow.AddMinutes(4)
do {
    $app = kubectl @kube -n argocd get application $namespace -o json | ConvertFrom-Json
    if ($app.status.sync.status -eq 'Synced' -and $app.status.health.status -eq 'Healthy' -and !$app.operation) { break }
    if ([datetime]::UtcNow -gt $deadline) { throw 'Check application health and sync status in Argo CD.' }
    Start-Sleep -Seconds 4
} while ($true)
& "$PSScriptRoot/release-local.ps1" -CheckOnly

function Open-LocalService([string]$NamespaceName, [string]$Service, [int]$Port, [int]$Target, [string]$Url, [string]$Title) {
    $forward = $null
    $listener = Get-NetTCPConnection -State Listen -LocalPort $Port -ErrorAction SilentlyContinue
    for ($i=0; $i -lt 15; $i++) {
        if (!$listener -and !$forward) {
            $forward = Start-Process -FilePath kubectl -WindowStyle Hidden -PassThru -ArgumentList (
                $kube + @('-n', $NamespaceName, 'port-forward', "service/$Service", "${Port}:$Target")
            )
        }
        if ($forward -and $forward.HasExited) { throw "kubectl port-forward exited for $Service." }
        try {
            $response = Invoke-WebRequest -NoProxy -Uri $Url -SkipCertificateCheck:($Url.StartsWith('https://localhost:')) -TimeoutSec 3 -MaximumRedirection 0
            if ($response.Content -match $Title) {
                Write-Host "$Service $Url"
                return
            }
        } catch { }
        Start-Sleep -Seconds 1
        # После смены pod старый kubectl может завершиться только при первом обращении к порту.
        if ($listener) { $listener = Get-NetTCPConnection -State Listen -LocalPort $Port -ErrorAction SilentlyContinue }
    }
    throw "Could not verify $Url."
}

Open-LocalService $namespace booking-frontend 5174 80 'http://localhost:5174/' 'Hotel Booking'
if (!$SkipArgoUI) {
    Open-LocalService argocd argocd-server 8444 443 'https://localhost:8444/' 'Argo CD'
}
