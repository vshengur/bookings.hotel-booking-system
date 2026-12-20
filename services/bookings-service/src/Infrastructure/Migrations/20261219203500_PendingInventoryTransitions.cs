using BookingService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace BookingService.Infrastructure.Migrations;

// Infrastructure journal managed with explicit SQL, outside the aggregate model.
[DbContext(typeof(BookingDbContext))]
[Migration("20261219203500_PendingInventoryTransitions")]
public sealed class PendingInventoryTransitions : Migration
{
    protected override void Up(MigrationBuilder builder) => builder.Sql("""
        CREATE TABLE pending_inventory_transitions (
            booking_id uuid PRIMARY KEY REFERENCES bookings(id),
            target text NOT NULL CHECK (target IN ('Confirmed','Cancelled','Expired','Failed')),
            reason text,
            created_at timestamptz NOT NULL DEFAULT now(),
            retry_at timestamptz NOT NULL DEFAULT now() + interval '10 seconds',
            attempts integer NOT NULL DEFAULT 0
        );
        CREATE INDEX ix_pending_inventory_retry ON pending_inventory_transitions (retry_at);
        """);

    protected override void Down(MigrationBuilder builder) => builder.Sql("""
        DO $$ BEGIN
            IF EXISTS (SELECT 1 FROM pending_inventory_transitions) THEN
                RAISE EXCEPTION 'Resolve pending inventory transitions before rollback';
            END IF;
        END $$;
        DROP TABLE pending_inventory_transitions;
        """);
}
