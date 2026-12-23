#Requires -Version 7.4
param([Parameter(Mandatory)][ValidateSet('admin','manager')][string]$Role)
$ErrorActionPreference='Stop'
$credential=Import-Clixml -LiteralPath (Join-Path $env:LOCALAPPDATA "HotelBooking/$Role.xml")
if ($credential.UserName -ne "$Role@booking.test") { throw 'Unexpected staff identity' }
Set-Clipboard -Value $credential.GetNetworkCredential().Password
Write-Host "Password copied for $($credential.UserName). Clear your clipboard after sign-in."
