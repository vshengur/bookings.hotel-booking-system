-- Serialize concurrent first starts. All schema changes run in one transaction.
SELECT pg_advisory_xact_lock(701299845);
-- Prevent delayed deliveries and in-flight preference writes from reviving an erased account.
CREATE TABLE IF NOT EXISTS closed_guests (subject_hash bytea PRIMARY KEY);
-- Keep only the deduplication key, including across imports and policy changes.
CREATE TABLE IF NOT EXISTS retired_notices (notice_hash bytea PRIMARY KEY);
CREATE OR REPLACE FUNCTION notice_key(booking uuid, state text) RETURNS bytea
    LANGUAGE sql IMMUTABLE STRICT AS $$
    SELECT sha256(uuid_send(booking) || convert_to(state, 'UTF8'))
$$;
CREATE OR REPLACE FUNCTION guard_closed_guest() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    PERFORM pg_advisory_xact_lock_shared(hashtextextended(NEW.guest_id::text, 1));
    IF EXISTS (SELECT FROM closed_guests WHERE subject_hash = sha256(uuid_send(NEW.guest_id))) THEN
        RETURN NULL;
    END IF;
    IF TG_TABLE_NAME = 'booking_notifications' THEN
        PERFORM pg_advisory_xact_lock(hashtextextended(NEW.booking_id::text, 2));
        IF EXISTS (SELECT FROM retired_notices WHERE notice_hash = notice_key(NEW.booking_id, NEW.status)) THEN
            RETURN NULL;
        END IF;
    END IF;
    RETURN NEW;
END $$;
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
CREATE OR REPLACE TRIGGER skip_closed_notices BEFORE INSERT ON booking_notifications
    FOR EACH ROW EXECUTE FUNCTION guard_closed_guest();
CREATE OR REPLACE TRIGGER skip_closed_preferences BEFORE INSERT ON notification_preferences
    FOR EACH ROW EXECUTE FUNCTION guard_closed_guest();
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
CREATE INDEX IF NOT EXISTS ix_notice_age ON booking_notifications (created_at, id);
-- Preserve monotonic delivery counters without keeping identifiers or errors.
CREATE TABLE IF NOT EXISTS retired_mail_counts (
    singleton boolean PRIMARY KEY CHECK (singleton),
    attempts bigint NOT NULL, sent bigint NOT NULL, failed bigint NOT NULL, skipped bigint NOT NULL,
    lookup_failures bigint NOT NULL, found bigint NOT NULL, missing bigint NOT NULL
);
INSERT INTO retired_mail_counts VALUES (true,0,0,0,0,0,0,0) ON CONFLICT DO NOTHING;
CREATE OR REPLACE FUNCTION count_removed_mail() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    UPDATE retired_mail_counts c SET
        attempts=c.attempts+r.attempts, sent=c.sent+r.sent, failed=c.failed+r.failed,
        skipped=c.skipped+r.skipped, lookup_failures=c.lookup_failures+r.lookup_failures,
        found=c.found+r.found, missing=c.missing+r.missing
    FROM (SELECT sum(attempts) attempts, count(sent_at) sent, count(failed_at) failed,
                 count(skipped_at) skipped, sum(lookup_failures) lookup_failures,
                 count(*) FILTER (WHERE guest_lookup='found') found,
                 count(*) FILTER (WHERE guest_lookup='missing') missing FROM removed) r
    WHERE r.attempts IS NOT NULL;
    RETURN NULL;
END $$;
CREATE OR REPLACE TRIGGER archive_mail_counts AFTER DELETE ON email_outbox
    REFERENCING OLD TABLE AS removed FOR EACH STATEMENT EXECUTE FUNCTION count_removed_mail();
CREATE OR REPLACE VIEW notice_retention AS
    SELECT n.id, n.created_at, n.guest_id,
           greatest(n.created_at, n.check_out::timestamp AT TIME ZONE 'UTC',
                    o.sent_at, o.skipped_at, o.failed_at) AS last_activity
    FROM booking_notifications n LEFT JOIN email_outbox o ON o.notice_id=n.id
    WHERE o.notice_id IS NULL OR coalesce(o.sent_at,o.skipped_at,o.failed_at) IS NOT NULL;
CREATE OR REPLACE FUNCTION notify_booking_inbox() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    PERFORM pg_notify('booking_inbox', NEW.guest_id::text);
    RETURN NEW;
END $$;
CREATE OR REPLACE TRIGGER booking_inbox_changed AFTER INSERT OR UPDATE OF read_at ON booking_notifications
    FOR EACH ROW WHEN (NEW.status NOT IN ('Created','Reserved')) EXECUTE FUNCTION notify_booking_inbox();
