using BookingService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace BookingService.Infrastructure.Migrations;

[DbContext(typeof(BookingDbContext))]
[Migration("20261220132000_BookingHoldMinutes")]
public sealed class BookingHoldMinutes : Migration
{
    protected override void Up(MigrationBuilder builder) =>
        builder.Sql("ALTER TABLE bookings ADD COLUMN hold_minutes integer NOT NULL DEFAULT 15 CHECK (hold_minutes BETWEEN 1 AND 1440)");

    protected override void Down(MigrationBuilder builder) =>
        builder.DropColumn("hold_minutes", "bookings");
}
