-- Serialize concurrent first starts. All schema changes run in one transaction.
SELECT pg_advisory_xact_lock(701299845);
CREATE TABLE IF NOT EXISTS booking_notifications (
    id uuid PRIMARY KEY,
    booking_id uuid NOT NULL,
    guest_id uuid NOT NULL,
    status text NOT NULL,
    check_in date NOT NULL,
    check_out date NOT NULL CHECK (check_out > check_in),
    created_at timestamptz NOT NULL,
    read_at timestamptz,
    UNIQUE (booking_id, status)
);
ALTER TABLE booking_notifications ADD COLUMN IF NOT EXISTS pms_number text;
ALTER TABLE booking_notifications DROP CONSTRAINT IF EXISTS booking_notifications_status_check;
DO $$
BEGIN
    IF NOT EXISTS (SELECT FROM pg_constraint WHERE conrelid='booking_notifications'::regclass
                   AND conname='booking_notice_status_v1') THEN
        ALTER TABLE booking_notifications ADD CONSTRAINT booking_notice_status_v1
            CHECK (status IN ('Created','Reserved','Confirmed','Cancelled','Expired','Failed'));
    END IF;
END $$;
CREATE INDEX IF NOT EXISTS ix_notices_guest ON booking_notifications (guest_id, created_at DESC, id DESC);
CREATE TABLE IF NOT EXISTS notification_preferences (
    guest_id uuid PRIMARY KEY,
    email_enabled boolean NOT NULL
);
CREATE TABLE IF NOT EXISTS email_outbox (
    notice_id uuid PRIMARY KEY REFERENCES booking_notifications(id),
    attempts integer NOT NULL DEFAULT 0,
    retry_at timestamptz NOT NULL DEFAULT now(),
    sent_at timestamptz,
    skipped_at timestamptz
);
ALTER TABLE email_outbox ADD COLUMN IF NOT EXISTS failed_at timestamptz;
ALTER TABLE email_outbox ADD COLUMN IF NOT EXISTS last_error text;
ALTER TABLE email_outbox ADD COLUMN IF NOT EXISTS guest_lookup text;
ALTER TABLE email_outbox ADD COLUMN IF NOT EXISTS lookup_failures integer NOT NULL DEFAULT 0;
CREATE INDEX IF NOT EXISTS ix_mail_due ON email_outbox (retry_at)
    WHERE sent_at IS NULL AND skipped_at IS NULL;
CREATE OR REPLACE FUNCTION notify_booking_inbox() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    PERFORM pg_notify('booking_inbox', NEW.guest_id::text);
    RETURN NEW;
END $$;
CREATE OR REPLACE TRIGGER booking_inbox_changed AFTER INSERT OR UPDATE OF read_at ON booking_notifications
    FOR EACH ROW WHEN (NEW.status NOT IN ('Created','Reserved')) EXECUTE FUNCTION notify_booking_inbox();
