#requires -Version 7.4
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$cluster = @('--context','hotel-booking','-n','hotel-booking-local')
if (!(kubectl @cluster get secret guest-internal-access --ignore-not-found -o name)) {
    if (kubectl @cluster get pvc guest-db-data --ignore-not-found -o name) {
        throw 'Existing guest volume. Restore its original guest-internal-access Secret.'
    }
    $data = @{
        'postgres-password' = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
        GUEST_SERVICE_KEY = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    }
    @{ apiVersion='v1'; kind='Secret'; metadata=@{name='guest-internal-access'}; stringData=$data } |
        ConvertTo-Json -Compress | kubectl @cluster create -f -
}
if (!(kubectl @cluster get secret guest-profile-storage --ignore-not-found -o name)) {
    if (kubectl @cluster get pvc guest-db-data --ignore-not-found -o name) {
        # Refuse to silently generate a replacement key for an existing encrypted volume.
        $legacy = kubectl @cluster exec deploy/guest-db -- psql -XqAt -U postgres -d guests -c "SELECT to_regclass('guest_storage') IS NULL AND EXISTS(SELECT 1 FROM information_schema.columns WHERE table_schema='public' AND table_name='guests' AND column_name='email')"
        if ($legacy -cne 't') { throw 'Existing guest volume. Restore its original guest-profile-storage Secret.' }
    }
    $storage = @{GUEST_PROFILE_KEY=[Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))}
    @{apiVersion='v1';kind='Secret';metadata=@{name='guest-profile-storage'};immutable=$true;stringData=$storage} |
        ConvertTo-Json -Compress | kubectl @cluster create -f -
}
