using BookingService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace BookingService.Infrastructure.Migrations;

[DbContext(typeof(BookingDbContext))]
[Migration("20261219210000_BookingNotifications")]
public sealed class BookingNotifications : Migration
{
    protected override void Up(MigrationBuilder builder) => builder.Sql("""
        CREATE TABLE booking_notifications (
            id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
            booking_id uuid NOT NULL REFERENCES bookings(id),
            guest_id uuid NOT NULL,
            status text NOT NULL CHECK (status IN ('Confirmed','Cancelled','Expired','Failed')),
            created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            read_at timestamptz,
            UNIQUE (booking_id, status)
        );
        CREATE INDEX ix_booking_notifications_guest ON booking_notifications (guest_id, created_at DESC, id DESC);
        CREATE FUNCTION notify_booking_inbox() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            PERFORM pg_notify('booking_inbox', NEW.guest_id::text);
            RETURN NEW;
        END $$;
        CREATE TRIGGER booking_inbox_changed AFTER INSERT OR UPDATE OF read_at ON booking_notifications
            FOR EACH ROW EXECUTE FUNCTION notify_booking_inbox();
        """);

    protected override void Down(MigrationBuilder builder) =>
        builder.Sql("DROP TABLE booking_notifications; DROP FUNCTION notify_booking_inbox();");
}
