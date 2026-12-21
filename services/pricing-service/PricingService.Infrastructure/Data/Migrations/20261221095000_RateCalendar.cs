using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PricingService.Infrastructure.Data.Migrations;

[DbContext(typeof(PricingDbContext))]
[Migration("20261221095000_RateCalendar")]
public sealed class RateCalendar : Migration
{
    protected override void Up(MigrationBuilder builder) =>
        builder.Sql("ALTER TABLE room_prices ADD COLUMN calendar jsonb, ADD COLUMN revision bigint NOT NULL DEFAULT 0");

    protected override void Down(MigrationBuilder builder) =>
        builder.Sql("ALTER TABLE room_prices DROP COLUMN calendar, DROP COLUMN revision");
}
