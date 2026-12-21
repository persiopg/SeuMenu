using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MenuD.Infrastructure.Data.Migrations;

/// <inheritdoc />
public partial class _20261221001830_HorarioBairrosCuponsTamanhos : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "UseSchedule",
            table: "Stores",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "CouponCode",
            table: "Orders",
            type: "character varying(20)",
            maxLength: 20,
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "Discount",
            table: "Orders",
            type: "numeric(10,2)",
            precision: 10,
            scale: 2,
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.AddColumn<Guid>(
            name: "SecondFlavorId",
            table: "OrderItems",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "SecondFlavorName",
            table: "OrderItems",
            type: "character varying(120)",
            maxLength: 120,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "SizeName",
            table: "OrderItems",
            type: "character varying(40)",
            maxLength: 40,
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "AllowsHalf",
            table: "Categories",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<int>(
            name: "HalfPricing",
            table: "Categories",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.CreateTable(
            name: "Coupons",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                StoreId = table.Column<Guid>(type: "uuid", nullable: false),
                Code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                Kind = table.Column<int>(type: "integer", nullable: false),
                Value = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: false),
                MinOrder = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: false),
                ExpiresOn = table.Column<DateOnly>(type: "date", nullable: true),
                MaxUses = table.Column<int>(type: "integer", nullable: true),
                Uses = table.Column<int>(type: "integer", nullable: false),
                OncePerPhone = table.Column<bool>(type: "boolean", nullable: false),
                IsActive = table.Column<bool>(type: "boolean", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Coupons", x => x.Id);
                table.ForeignKey(
                    name: "FK_Coupons_Stores_StoreId",
                    column: x => x.StoreId,
                    principalTable: "Stores",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "DeliveryZones",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                StoreId = table.Column<Guid>(type: "uuid", nullable: false),
                Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                Fee = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DeliveryZones", x => x.Id);
                table.ForeignKey(
                    name: "FK_DeliveryZones_Stores_StoreId",
                    column: x => x.StoreId,
                    principalTable: "Stores",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "OpeningPeriods",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                StoreId = table.Column<Guid>(type: "uuid", nullable: false),
                Day = table.Column<int>(type: "integer", nullable: false),
                Opens = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                Closes = table.Column<TimeOnly>(type: "time without time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OpeningPeriods", x => x.Id);
                table.ForeignKey(
                    name: "FK_OpeningPeriods_Stores_StoreId",
                    column: x => x.StoreId,
                    principalTable: "Stores",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "ProductSizes",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProductId = table.Column<Guid>(type: "uuid", nullable: false),
                Name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                Price = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: false),
                SortOrder = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProductSizes", x => x.Id);
                table.ForeignKey(
                    name: "FK_ProductSizes_Products_ProductId",
                    column: x => x.ProductId,
                    principalTable: "Products",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Coupons_StoreId_Code",
            table: "Coupons",
            columns: new[] { "StoreId", "Code" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_DeliveryZones_StoreId",
            table: "DeliveryZones",
            column: "StoreId");

        migrationBuilder.CreateIndex(
            name: "IX_OpeningPeriods_StoreId",
            table: "OpeningPeriods",
            column: "StoreId");

        migrationBuilder.CreateIndex(
            name: "IX_ProductSizes_ProductId",
            table: "ProductSizes",
            column: "ProductId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "Coupons");

        migrationBuilder.DropTable(
            name: "DeliveryZones");

        migrationBuilder.DropTable(
            name: "OpeningPeriods");

        migrationBuilder.DropTable(
            name: "ProductSizes");

        migrationBuilder.DropColumn(
            name: "UseSchedule",
            table: "Stores");

        migrationBuilder.DropColumn(
            name: "CouponCode",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "Discount",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "SecondFlavorId",
            table: "OrderItems");

        migrationBuilder.DropColumn(
            name: "SecondFlavorName",
            table: "OrderItems");

        migrationBuilder.DropColumn(
            name: "SizeName",
            table: "OrderItems");

        migrationBuilder.DropColumn(
            name: "AllowsHalf",
            table: "Categories");

        migrationBuilder.DropColumn(
            name: "HalfPricing",
            table: "Categories");
    }
}
