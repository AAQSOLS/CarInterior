using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CarInterior.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class OrdersApiIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_outbox_notifications_status_next_attempt_at",
                table: "outbox_notifications",
                columns: new[] { "status", "next_attempt_at" });

            migrationBuilder.CreateIndex(
                name: "IX_orders_created_at",
                table: "orders",
                column: "created_at");

            migrationBuilder.CreateIndex(
                name: "IX_orders_CustomerPhone_created_at",
                table: "orders",
                columns: new[] { "CustomerPhone", "created_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_outbox_notifications_status_next_attempt_at",
                table: "outbox_notifications");

            migrationBuilder.DropIndex(
                name: "IX_orders_created_at",
                table: "orders");

            migrationBuilder.DropIndex(
                name: "IX_orders_CustomerPhone_created_at",
                table: "orders");
        }
    }
}
