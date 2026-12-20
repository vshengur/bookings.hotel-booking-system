$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$sourceMigrations = Join-Path $root 'services/room-service/migrations'
$chartMigrations = Join-Path $root 'deploy/local/files/migrations'
$sourceFiles = @(Get-ChildItem -LiteralPath $sourceMigrations -Filter '*.sql' | Sort-Object Name)
$chartFiles = @(Get-ChildItem -LiteralPath $chartMigrations -Filter '*.sql' | Sort-Object Name)
if (($sourceFiles.Name -join '|') -ne ($chartFiles.Name -join '|')) { throw 'Chart migration list is out of sync.' }
foreach ($file in $sourceFiles) {
    if ((Get-FileHash -LiteralPath $file.FullName).Hash -ne (Get-FileHash -LiteralPath (Join-Path $chartMigrations $file.Name)).Hash) { throw "Chart migration differs: $($file.Name)" }
}
Write-Host 'Chart migrations match room-service migrations.'

$sourceGateway = Join-Path $root 'services/dev-gateway/nginx/conf.d/gateway.conf'
$chartGateway = Join-Path $root 'deploy/local/files/gateway/gateway.conf'
if ((Get-FileHash -LiteralPath $sourceGateway).Hash -ne (Get-FileHash -LiteralPath $chartGateway).Hash) {
    throw 'Gateway authorization rules differ from the local chart.'
}
