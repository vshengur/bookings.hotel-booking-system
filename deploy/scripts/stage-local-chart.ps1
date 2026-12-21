#requires -Version 7.4
# Serve one immutable Helm package inside Minikube. This never syncs an Application.
param([switch]$CheckOnly)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$cluster = @('--context','hotel-booking','-n','argocd')
$chart = (Resolve-Path "$PSScriptRoot/../local").Path
$version = '0.9.0'
$name = 'booking-chart-' + $version.Replace('.','-')
$url = "http://$name.argocd.svc.cluster.local"
$archive = "hotel-booking-local-$version.tgz"
& "$PSScriptRoot/test-chart.ps1"

# Hash the input files, not Helm's timestamped archive. Reject unrelated files
# (especially local values and credentials) before packaging anything.
$files = Get-ChildItem -LiteralPath $chart -Recurse -Force -File | Sort-Object FullName
$manifest = foreach ($file in $files) {
    $path = [IO.Path]::GetRelativePath($chart, $file.FullName).Replace('\','/')
    if ($file.LinkType -or $path -cnotmatch '^(Chart\.yaml|values\.yaml|templates/(config|gateway|infra|mailpit|postgres|services)\.yaml|files/gateway/(gateway|nginx|upstreams)\.conf|files/migrations/\d{3}_[a-z_]+\.sql)$') {
        throw "Unexpected chart file $path."
    }
    "$path $((Get-FileHash -LiteralPath $file.FullName).Hash)"
}
$digest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes(($manifest -join "|"))))
$temp = [IO.Directory]::CreateTempSubdirectory('booking-chart-')
try {
    helm package $chart --destination $temp.FullName
    $package = Join-Path $temp.FullName $archive
    if (!(Test-Path -LiteralPath $package)) { throw "Expected $archive." }
    $entries = @(tar -tf $package)
    $allowed = @($manifest | ForEach-Object { 'hotel-booking-local/' + ($_ -split ' ')[0] })
    if (Compare-Object $allowed $entries -CaseSensitive) { throw 'Unexpected chart archive contents.' }
    helm repo index $temp.FullName --url $url
    helm lint $package
    if ($CheckOnly) { return }
    $stored = kubectl @cluster get configmap $name --ignore-not-found -o json | ConvertFrom-Json
    if ($stored) {
        if (!$stored.immutable -or $stored.data.sourceHash -cne $digest) {
            throw "Chart $version already exists with different content. Use a new version."
        }
    } else {
        $map = kubectl @cluster create configmap $name --from-file=$package --from-file="$(Join-Path $temp.FullName 'index.yaml')" --from-literal="sourceHash=$digest" --dry-run=client -o json | ConvertFrom-Json
        $map | Add-Member -NotePropertyName immutable -NotePropertyValue $true
        $map | ConvertTo-Json -Depth 10 | kubectl @cluster create -f -
    }
} finally {
    # Only delete our two generated files and the empty private directory.
    foreach ($file in $archive,'index.yaml') { [IO.File]::Delete((Join-Path $temp.FullName $file)) }
    $temp.Delete()
}
@"
apiVersion: apps/v1
kind: Deployment
metadata:
  name: $name
spec:
  replicas: 1
  selector:
    matchLabels: {app: $name}
  template:
    metadata:
      labels: {app: $name}
    spec:
      automountServiceAccountToken: false
      containers:
        - name: helm
          image: nginx:1.27-alpine
          imagePullPolicy: IfNotPresent
          volumeMounts:
            - name: chart
              mountPath: /usr/share/nginx/html
              readOnly: true
          readinessProbe:
            httpGet: {path: /index.yaml, port: 80}
            periodSeconds: 5
      volumes:
        - name: chart
          configMap:
            name: $name
            items:
              - {key: index.yaml, path: index.yaml}
              - {key: $archive, path: $archive}
---
apiVersion: v1
kind: Service
metadata:
  name: $name
spec:
  type: ClusterIP
  selector: {app: $name}
  ports:
    - {port: 80, targetPort: 80}
---
apiVersion: v1
kind: Secret
metadata:
  name: $name
  labels:
    argocd.argoproj.io/secret-type: repository
stringData:
  type: helm
  name: $name
  url: $url
"@ | kubectl @cluster apply -f -
kubectl @cluster rollout status "deployment/$name" --timeout=90s
Write-Host "Ready for Argo CD at $url (chart $version)."
