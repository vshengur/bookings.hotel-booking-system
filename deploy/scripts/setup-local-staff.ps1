#Requires -Version 7.4
param()
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
if (!$IsWindows) { throw 'Requires Windows credential encryption.' }
$directory=Join-Path $env:LOCALAPPDATA HotelBooking
$null=New-Item -ItemType Directory -Path $directory -Force
$gateway='http://localhost:5174'
$cluster=@('--context','hotel-booking','-n','hotel-booking-local')

function Invoke-StaffApi($Method,$Path,$Expected,$Token,$Body) {
    $options=@{Method=$Method;Uri="$gateway/api/$Path";NoProxy=$true;TimeoutSec=12;SkipHttpErrorCheck=$true;MaximumRedirection=0}
    if ($Token) { $options.Headers=@{Authorization="Bearer $Token"} }
    if ($Body) { $options.ContentType='application/json'; $options.Body=$Body | ConvertTo-Json -Compress }
    $res=Invoke-WebRequest @options
    if ($res.StatusCode -ne $Expected) { throw "$Method $Path returned $($res.StatusCode)" }
    if ($res.Content) { $res.Content | ConvertFrom-Json }
}

function Connect-LocalStaff($Role,$Name) {
    $email="$Role@booking.test"
    $file=Join-Path $directory "$Role.xml"
    $pending="$file.pending"
    $create=!(Test-Path -LiteralPath $file)
    if ($create -and !(Test-Path -LiteralPath $pending)) {
        $random=[Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(24))
        $secure=ConvertTo-SecureString -AsPlainText $random -Force
        [pscredential]::new($email,$secure) | Export-Clixml -LiteralPath $pending -NoClobber
    }
    $source=if ($create) { $pending } else { $file }
    $credential=Import-Clixml -LiteralPath $source
    if ($credential.UserName -cne $email) { throw 'Unexpected credential' }
    $login=@{email=$email;password=$credential.GetNetworkCredential().Password}
    if ($create) {
        try {
            ($login+@{role=$Role;name=$Name}) | ConvertTo-Json -Compress |
                kubectl @cluster exec -i deploy/auth-service -- ./bookings-auth-service provision-staff *> $null
        } catch {
            # Прерванный запуск мог уже создать запись. Подтверждаем её только входом с сохранённым паролем.
            Write-Host "Checking pending $Role account"
        }
    }
    $token=(Invoke-StaffApi POST auth/staff/login 200 $null $login).token
    if (!$token) { throw 'Missing staff session' }
    $claims=(Invoke-StaffApi GET auth/validate-token 200 $token).claims
    if ($claims.email -cne $email -or $claims.role -cne $Role) { throw 'Unexpected staff identity' }
    return @{token=$token;id=$claims.sub;created=$create;pending=$pending;file=$file}
}

$listeners=Get-NetTCPConnection -State Listen -LocalPort 5174
if (!$listeners) { throw 'Run start-local.ps1 first' }
foreach ($listener in $listeners) {
    $process=Get-Process -Id $listener.OwningProcess
    if ($process.ProcessName -ne 'kubectl' -or !$process.CommandLine.EndsWith('--context hotel-booking -n hotel-booking-local port-forward service/booking-frontend 5174:80')) {
        throw 'Expected port-forward from start-local.ps1'
    }
}
$null=kubectl @cluster rollout status deploy/auth-service --timeout=30s
$admin=Connect-LocalStaff admin 'System Administrator'
$catalogue=Invoke-StaffApi GET rooms/catalogue 200 $admin.token
$hotel=$catalogue.hotels | Where-Object id -eq 1
if ($hotel.name -ne 'Grand Central Hotel') { throw 'Expected Grand Central Hotel at ID 1' }
$manager=Connect-LocalStaff manager 'Hotel Manager'
$managers=Invoke-StaffApi GET auth/managers 200 $admin.token
if ($manager.id -notin $managers.id) { throw 'Missing manager' }
$null=Invoke-StaffApi GET auth/managers 403 $manager.token
if ($manager.created) {
    $null=Invoke-StaffApi PUT "rooms/catalogue/properties/1/managers/$($manager.id)" 204 $admin.token
}
$scope=Invoke-StaffApi GET rooms/catalogue 200 $manager.token
if ($manager.created -and ($scope.hotels.Count -ne 1 -or $scope.hotels[0].id -ne 1 -or
    ($scope.rooms | Where-Object hotel_id -ne 1))) { throw 'Unexpected manager scope' }
foreach ($account in $admin,$manager) {
    if ($account.created) { Move-Item -LiteralPath $account.pending -Destination $account.file }
}
Write-Host "PASS admin properties $($catalogue.hotels.Count), manager properties $($scope.hotels.Count), manager directory denied (403)"
Write-Host "Staff credentials encrypted under $directory"
