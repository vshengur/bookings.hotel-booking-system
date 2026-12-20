using BookingService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace BookingService.Infrastructure.Migrations;

[DbContext(typeof(BookingDbContext))]
[Migration("20261220135000_GuestHistoryIndex")]
public sealed class GuestHistoryIndex : Migration
{
    protected override void Up(MigrationBuilder builder) =>
        builder.CreateIndex("ix_bookings_guest_id_created_at_utc_id", "bookings", new[] { "guest_id", "created_at_utc", "id" });

    protected override void Down(MigrationBuilder builder) =>
        builder.DropIndex("ix_bookings_guest_id_created_at_utc_id", "bookings");
}
