using BookingService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace BookingService.Infrastructure.Migrations;

[DbContext(typeof(BookingDbContext))]
[Migration("20261221095500_BookingNightlyAmounts")]
public sealed class BookingNightlyAmounts : Migration
{
    protected override void Up(MigrationBuilder builder) => builder.Sql("""
        ALTER TABLE booking_line_items
          ADD COLUMN nightly_amounts numeric[],
          ADD COLUMN quoted_total numeric(18,2),
          ADD CONSTRAINT ck_nightly_amounts CHECK (
            (nightly_amounts IS NULL AND quoted_total IS NULL) OR
            (nightly_amounts IS NOT NULL AND cardinality(nightly_amounts) = nights
             AND quoted_total IS NOT NULL AND quoted_total > 0));
        """);

    protected override void Down(MigrationBuilder builder) =>
        builder.Sql("ALTER TABLE booking_line_items DROP COLUMN nightly_amounts, DROP COLUMN quoted_total");
}
