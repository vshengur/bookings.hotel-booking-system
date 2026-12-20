#requires -Version 7.4
# Mount the candidate config in an isolated pod, without changing the live service selector.
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$cluster = @('--context','hotel-booking','-n','hotel-booking-local')
$id = 'guest-probe-' + [guid]::NewGuid().ToString('N').Substring(0,12)
$chart = Join-Path $PSScriptRoot '../local'
$config = (helm template hotel-booking $chart --show-only templates/config.yaml) -join "`n"
$part = @($config -split '(?m)^---\s*\n' | Where-Object { $_ -match '(?m)^  name: booking-gateway-config$' })
if ($part.Count -ne 1) { throw 'Expected one gateway ConfigMap.' }
$manifest = (helm template hotel-booking $chart --show-only templates/gateway.yaml) -join "`n"
$deployment = @($manifest -split '(?m)^---\s*\n' | Where-Object { $_ -match '(?m)^kind: Deployment' })
if ($deployment.Count -ne 1) { throw 'Expected one gateway Deployment.' }
$spec = ($deployment[0] | kubectl @cluster create --dry-run=client -f - -o json | ConvertFrom-Json).spec.template.spec
$spec.volumes[0].configMap.name = $id
$pod = @{ apiVersion='v1'; kind='Pod'; metadata=@{name=$id}; spec=$spec }
$part[0].Replace('name: booking-gateway-config',"name: $id") | kubectl @cluster create -f -
try {
    $pod | ConvertTo-Json -Depth 32 | kubectl @cluster create -f -
    try {
        kubectl @cluster wait --for=condition=Ready "pod/$id" --timeout=90s
        $probe = @'
nginx -t || exit 1
for path in /healthz /api/guests/me /api/guests/00000000-0000-0000-0000-000000000001 /api/notifications/metrics; do
    wget -S -O /dev/null "http://127.0.0.1:8080$path" 2>&1 | awk '/^  HTTP\// { print $2 }'
done
wget -S -O /dev/null --post-data='{}' http://127.0.0.1:8080/api/guests 2>&1 | awk '/^  HTTP\// { print $2 }'
'@
        $codes = @(kubectl @cluster exec $id -- sh -c ($probe.Replace("`r",'')))
        if (($codes -join ',') -ne '200,401,401,401,401') { throw "Unexpected gateway responses $codes" }
        Write-Host "PASS candidate nginx config, health and anonymous requests: $codes"
    } finally {
        kubectl @cluster delete pod $id --wait=true
    }
} finally {
    kubectl @cluster delete configmap $id
}
