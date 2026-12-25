using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MenuD.Infrastructure.Data.Migrations;

/// <inheritdoc />
public partial class _20261224145937_AssinaturaNoCartao : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "ExternalId",
            table: "StorePayments",
            type: "character varying(64)",
            maxLength: 64,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "StoreSubscriptions",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                StoreId = table.Column<Guid>(type: "uuid", nullable: false),
                ExternalId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                Status = table.Column<int>(type: "integer", nullable: false),
                Cycle = table.Column<int>(type: "integer", nullable: false),
                Amount = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: false),
                PayerEmail = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                CheckoutUrl = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                FirstChargeOn = table.Column<DateOnly>(type: "date", nullable: true),
                ChargeDeclined = table.Column<bool>(type: "boolean", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_StoreSubscriptions", x => x.Id);
                table.ForeignKey(
                    name: "FK_StoreSubscriptions_Stores_StoreId",
                    column: x => x.StoreId,
                    principalTable: "Stores",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_StorePayments_ExternalId",
            table: "StorePayments",
            column: "ExternalId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_StoreSubscriptions_ExternalId",
            table: "StoreSubscriptions",
            column: "ExternalId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_StoreSubscriptions_StoreId_Status",
            table: "StoreSubscriptions",
            columns: new[] { "StoreId", "Status" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "StoreSubscriptions");

        migrationBuilder.DropIndex(
            name: "IX_StorePayments_ExternalId",
            table: "StorePayments");

        migrationBuilder.DropColumn(
            name: "ExternalId",
            table: "StorePayments");
    }
}
