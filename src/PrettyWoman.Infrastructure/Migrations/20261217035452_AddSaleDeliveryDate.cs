using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrettyWoman.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddSaleDeliveryDate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "delivery_date",
                table: "sale_deliveries",
                type: "date",
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE sale_deliveries
                SET delivery_date = (created_at AT TIME ZONE 'America/Managua')::date;
                """);

            migrationBuilder.AlterColumn<DateOnly>(
                name: "delivery_date",
                table: "sale_deliveries",
                type: "date",
                nullable: false,
                oldClrType: typeof(DateOnly),
                oldType: "date",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_sale_deliveries_delivery_date_created_at_id",
                table: "sale_deliveries",
                columns: new[] { "delivery_date", "created_at", "id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_sale_deliveries_delivery_date_created_at_id",
                table: "sale_deliveries");

            migrationBuilder.DropColumn(
                name: "delivery_date",
                table: "sale_deliveries");
        }
    }
}
