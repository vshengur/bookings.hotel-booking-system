#requires -Version 7.4
[CmdletBinding()]
param([switch]$Compose)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$cluster = @('--context','hotel-booking','-n','hotel-booking-local')
$source = @('psql','-XqAt','-v','ON_ERROR_STOP=1','-d','booking')
$target = @('psql','-XqAt','-v','ON_ERROR_STOP=1','-d','notifications')
$export = @'
BEGIN READ ONLY;
DO $$
BEGIN
    IF EXISTS (SELECT FROM booking_notifications n JOIN bookings b ON b.id=n.booking_id
               WHERE n.guest_id <> b.guest_id) THEN RAISE EXCEPTION 'Legacy inbox owner mismatch'; END IF;
END $$;
COPY (
    SELECT n.id,n.booking_id,n.guest_id,n.status,b.check_in_date,b.check_out_date,n.created_at,n.read_at
    FROM booking_notifications n JOIN bookings b ON n.booking_id=b.id AND n.guest_id=b.guest_id
) TO STDOUT WITH (FORMAT csv);
COMMIT;
'@
# Stream only typed columns via COPY, never write a dump to disk. Abort the whole
# transaction on ID / owner mismatch. Historical notices never create mail jobs.
$import = @'
BEGIN;
CREATE TEMP TABLE imported (LIKE booking_notifications) ON COMMIT DROP;
COPY imported (id,booking_id,guest_id,status,check_in,check_out,created_at,read_at) FROM STDIN WITH (FORMAT csv);
'@
$verify = @'
\.
-- Older charts may not have initialized the retention schema yet.
DO $$
BEGIN
    IF to_regclass('retired_notices') IS NOT NULL THEN
        DELETE FROM imported i USING retired_notices r
        WHERE r.notice_hash=notice_key(i.booking_id,i.status);
    END IF;
END $$;
INSERT INTO booking_notifications AS n (id,booking_id,guest_id,status,check_in,check_out,created_at,read_at)
SELECT id,booking_id,guest_id,status,check_in,check_out,created_at,read_at FROM imported
ON CONFLICT (id) DO UPDATE SET read_at=excluded.read_at
WHERE n.read_at IS NULL AND excluded.read_at IS NOT NULL;
DO $$
BEGIN
    IF EXISTS (
        SELECT FROM imported i LEFT JOIN booking_notifications n ON n.id=i.id
        WHERE n.id IS NULL OR (n.booking_id,n.guest_id,n.status,n.check_in,n.check_out,n.created_at)
          IS DISTINCT FROM (i.booking_id,i.guest_id,i.status,i.check_in,i.check_out,i.created_at)
          OR (i.read_at IS NOT NULL AND n.read_at IS NULL)
    ) THEN RAISE EXCEPTION 'Inbox migration mismatch'; END IF;
END $$;
SELECT count(*) || ' notices verified, ' || count(read_at) || ' legacy read receipts' FROM imported;
COMMIT;
'@
function Get-ImportScript([string[]]$Rows) {
    # psql COPY requires consistent newlines, including the terminator on Windows.
    (@($import) + $Rows + @($verify) -join "`n").Replace("`r", '')
}
if ($Compose) {
    $composeArgs = @('compose','-f',"$PSScriptRoot/../../docker-compose.poc.yml",'exec','-T')
    $rows = @($export | docker @composeArgs bookings-db @source -U booking)
    Get-ImportScript $rows | docker @composeArgs notification-db @target -U notifications
} else {
    $rows = @($export | kubectl @cluster exec -i deploy/bookings-db -- @source -U postgres)
    Get-ImportScript $rows | kubectl @cluster exec -i deploy/notification-db -- @target -U postgres
}
