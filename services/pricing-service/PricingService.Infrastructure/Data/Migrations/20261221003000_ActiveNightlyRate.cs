using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace PricingService.Infrastructure.Data.Migrations;

[DbContext(typeof(PricingDbContext))]
[Migration("20261221003000_ActiveNightlyRate")]
public sealed class ActiveNightlyRate : Migration
{
    protected override void Up(MigrationBuilder builder) => builder.Sql("""
        CREATE UNIQUE INDEX ux_room_prices_active ON room_prices(room_id) WHERE is_active;
        -- InitialCreate seeds explicit IDs without advancing the PostgreSQL identity.
        SELECT setval(pg_get_serial_sequence('room_prices','id'),
            GREATEST((SELECT max(id) FROM room_prices), (SELECT last_value FROM room_prices_id_seq)), true)
        WHERE EXISTS (SELECT FROM room_prices);
        """);

    protected override void Down(MigrationBuilder builder) => builder.Sql("DROP INDEX ux_room_prices_active");
}
