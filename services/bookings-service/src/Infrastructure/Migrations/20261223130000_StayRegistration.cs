using BookingService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace BookingService.Infrastructure.Migrations;

[DbContext(typeof(BookingDbContext))]
[Migration("20261223130000_StayRegistration")]
public sealed class StayRegistration : Migration
{
    protected override void Up(MigrationBuilder builder) => builder.Sql("""
        ALTER TABLE bookings
          ADD COLUMN checked_in_at_utc timestamptz,
          ADD COLUMN checked_out_at_utc timestamptz,
          ADD COLUMN checked_in_by uuid,
          ADD COLUMN checked_out_by uuid,
          ADD CONSTRAINT ck_stay_registration CHECK (
            (checked_in_at_utc IS NULL) = (checked_in_by IS NULL)
            AND (checked_out_at_utc IS NULL) = (checked_out_by IS NULL)
            AND (checked_in_at_utc IS NULL OR status = 'Confirmed')
            AND (checked_out_at_utc IS NULL OR
                 (checked_in_at_utc IS NOT NULL AND checked_out_at_utc >= checked_in_at_utc)));
        """);

    protected override void Down(MigrationBuilder builder) => builder.Sql("""
        DO $$ BEGIN
            IF EXISTS (SELECT 1 FROM bookings WHERE checked_in_at_utc IS NOT NULL) THEN
                RAISE EXCEPTION 'Preserve registered stays before rollback';
            END IF;
        END $$;
        ALTER TABLE bookings DROP CONSTRAINT ck_stay_registration,
          DROP COLUMN checked_in_at_utc, DROP COLUMN checked_out_at_utc,
          DROP COLUMN checked_in_by, DROP COLUMN checked_out_by;
        """);
}
