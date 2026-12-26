using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CarInterior.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class StockRateList : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "on_rate_list",
                table: "stock_items",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "price_updated_at",
                table: "stock_items",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "sale_price",
                table: "stock_items",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "on_rate_list",
                table: "stock_items");

            migrationBuilder.DropColumn(
                name: "price_updated_at",
                table: "stock_items");

            migrationBuilder.DropColumn(
                name: "sale_price",
                table: "stock_items");
        }
    }
}
