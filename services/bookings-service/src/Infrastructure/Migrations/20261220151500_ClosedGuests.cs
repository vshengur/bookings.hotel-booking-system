using BookingService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace BookingService.Infrastructure.Migrations;

[DbContext(typeof(BookingDbContext))]
[Migration("20261220151500_ClosedGuests")]
public sealed class ClosedGuests : Migration
{
    protected override void Up(MigrationBuilder builder) =>
        builder.Sql("CREATE TABLE closed_guests (subject_hash bytea PRIMARY KEY)");

    protected override void Down(MigrationBuilder builder) => builder.Sql("""
        DO $$ BEGIN
            IF EXISTS (SELECT 1 FROM closed_guests) THEN
                RAISE EXCEPTION 'Cannot remove the account closure guard';
            END IF;
        END $$;
        DROP TABLE closed_guests;
        """);
}
