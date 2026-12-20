using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PaymentService.Infrastructure.Persistence;

namespace PaymentService.Infrastructure.Migrations;

[DbContext(typeof(PaymentDbContext))]
[Migration("20261115000000_AddWebhookEvents")]
public sealed class AddWebhookEvents : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("webhook_events", table => new
        {
            event_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
            message_id = table.Column<Guid>(type: "uuid", nullable: false),
            booking_id = table.Column<Guid>(type: "uuid", nullable: false),
            status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
            created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
            published_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
        }, constraints: table => table.PrimaryKey("pk_webhook_events", x => x.event_id));
    }
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("webhook_events");
}
