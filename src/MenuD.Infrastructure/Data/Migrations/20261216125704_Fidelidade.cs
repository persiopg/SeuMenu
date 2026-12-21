using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SeuMenu.Infrastructure.Data.Migrations;

/// <inheritdoc />
public partial class _20261216125704_Fidelidade : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "LoyaltyEnabled",
            table: "Stores",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<decimal>(
            name: "LoyaltyMinOrder",
            table: "Stores",
            type: "numeric(10,2)",
            precision: 10,
            scale: 2,
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.AddColumn<string>(
            name: "LoyaltyReward",
            table: "Stores",
            type: "character varying(120)",
            maxLength: 120,
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "LoyaltyStampsRequired",
            table: "Stores",
            type: "integer",
            nullable: false,
            defaultValue: 10);

        migrationBuilder.AddColumn<int>(
            name: "LoyaltyValidityDays",
            table: "Stores",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<Guid>(
            name: "CustomerId",
            table: "Orders",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "RewardRedeemed",
            table: "Orders",
            type: "character varying(120)",
            maxLength: 120,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "Customers",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                GoogleSubject = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                Email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                Name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                Code = table.Column<string>(type: "character varying(6)", maxLength: 6, nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Customers", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "LoyaltyStamps",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                StoreId = table.Column<Guid>(type: "uuid", nullable: false),
                CustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                OrderId = table.Column<Guid>(type: "uuid", nullable: false),
                EarnedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                RedeemedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                RedeemedByOrderId = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_LoyaltyStamps", x => x.Id);
                table.ForeignKey(
                    name: "FK_LoyaltyStamps_Customers_CustomerId",
                    column: x => x.CustomerId,
                    principalTable: "Customers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_LoyaltyStamps_Stores_StoreId",
                    column: x => x.StoreId,
                    principalTable: "Stores",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Orders_CustomerId",
            table: "Orders",
            column: "CustomerId");

        migrationBuilder.CreateIndex(
            name: "IX_Customers_Code",
            table: "Customers",
            column: "Code",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Customers_GoogleSubject",
            table: "Customers",
            column: "GoogleSubject",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_LoyaltyStamps_CustomerId",
            table: "LoyaltyStamps",
            column: "CustomerId");

        migrationBuilder.CreateIndex(
            name: "IX_LoyaltyStamps_OrderId",
            table: "LoyaltyStamps",
            column: "OrderId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_LoyaltyStamps_StoreId_CustomerId",
            table: "LoyaltyStamps",
            columns: new[] { "StoreId", "CustomerId" });

        migrationBuilder.AddForeignKey(
            name: "FK_Orders_Customers_CustomerId",
            table: "Orders",
            column: "CustomerId",
            principalTable: "Customers",
            principalColumn: "Id",
            onDelete: ReferentialAction.SetNull);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_Orders_Customers_CustomerId",
            table: "Orders");

        migrationBuilder.DropTable(
            name: "LoyaltyStamps");

        migrationBuilder.DropTable(
            name: "Customers");

        migrationBuilder.DropIndex(
            name: "IX_Orders_CustomerId",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "LoyaltyEnabled",
            table: "Stores");

        migrationBuilder.DropColumn(
            name: "LoyaltyMinOrder",
            table: "Stores");

        migrationBuilder.DropColumn(
            name: "LoyaltyReward",
            table: "Stores");

        migrationBuilder.DropColumn(
            name: "LoyaltyStampsRequired",
            table: "Stores");

        migrationBuilder.DropColumn(
            name: "LoyaltyValidityDays",
            table: "Stores");

        migrationBuilder.DropColumn(
            name: "CustomerId",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "RewardRedeemed",
            table: "Orders");
    }
}
