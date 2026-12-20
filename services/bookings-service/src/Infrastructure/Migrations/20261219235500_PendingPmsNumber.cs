using BookingService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace BookingService.Infrastructure.Migrations;

[DbContext(typeof(BookingDbContext))]
[Migration("20261219235500_PendingPmsNumber")]
public sealed class PendingPmsNumber : Migration
{
    protected override void Up(MigrationBuilder builder) =>
        builder.Sql("ALTER TABLE pending_inventory_transitions ADD COLUMN pms_number text");

    protected override void Down(MigrationBuilder builder) =>
        builder.Sql("ALTER TABLE pending_inventory_transitions DROP COLUMN pms_number");
}
