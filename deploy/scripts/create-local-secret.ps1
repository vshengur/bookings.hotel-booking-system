param([string]$Namespace = 'hotel-booking-local', [string]$Context = 'minikube')
$ErrorActionPreference = 'Stop'
$current = kubectl config current-context
if ($LASTEXITCODE -ne 0 -or $current -ne $Context) { throw "Expected kubectl context '$Context'; current context is '$current'." }
kubectl --context $Context get namespace $Namespace -o name 2>$null | Out-Null
if ($LASTEXITCODE -ne 0) {
    kubectl --context $Context create namespace $Namespace
    if ($LASTEXITCODE -ne 0) { throw 'Could not create namespace.' }
}
$internal = kubectl --context $Context -n $Namespace get secret booking-internal-access --ignore-not-found -o name
if ($LASTEXITCODE) { throw 'Cannot inspect internal access secret' }
if (!$internal) {
    $key = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    @{apiVersion='v1';kind='Secret';metadata=@{name='booking-internal-access'};stringData=@{BOOKING_SERVICE_KEY=$key}} |
        ConvertTo-Json -Compress | kubectl --context $Context -n $Namespace create -f -
    if ($LASTEXITCODE) { throw 'Cannot create internal access secret' }
}
kubectl --context $Context -n $Namespace get secret booking-local-secrets -o name 2>$null | Out-Null
if ($LASTEXITCODE -eq 0) { Write-Host 'Secret already exists; leaving it unchanged.'; exit 0 }
function New-LocalPassword {
    return [Convert]::ToHexString([System.Security.Cryptography.RandomNumberGenerator]::GetBytes(24)).ToLowerInvariant()
}
$postgresPassword = New-LocalPassword
$rabbitPassword = New-LocalPassword
$jwtSecret = New-LocalPassword
$webhookSecret = New-LocalPassword
$arguments = @('--context', $Context, '-n', $Namespace, 'create', 'secret', 'generic', 'booking-local-secrets',
    "--from-literal=postgres-password=$postgresPassword", "--from-literal=rabbitmq-password=$rabbitPassword",
    "--from-literal=DB_PASSWORD=$postgresPassword", "--from-literal=JWT_SECRET=$jwtSecret",
    "--from-literal=RabbitMq__Password=$rabbitPassword", "--from-literal=Psp__WebhookSecret=$webhookSecret",
    "--from-literal=ConnectionStrings__Db=Host=payment-db;Database=payment;Username=postgres;Password=$postgresPassword",
    "--from-literal=ConnectionStrings__Postgres=Host=bookings-db;Database=booking;Username=postgres;Password=$postgresPassword",
    "--from-literal=ConnectionStrings__DefaultConnection=Host=pricing-db;Database=pricing_db;Username=postgres;Password=$postgresPassword",
    "--from-literal=ConnectionStrings__RabbitMq=rabbitmq://booking:${rabbitPassword}@rabbitmq")
& kubectl @arguments
if ($LASTEXITCODE -ne 0) { throw 'Could not create local secret.' }
