using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SeuMenu.Infrastructure.Data.Migrations;

/// <inheritdoc />
public partial class _20261218183421_MensalidadeDasLojas : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateOnly>(
            name: "NextDueDate",
            table: "Stores",
            type: "date",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "BillingNotices",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                StoreId = table.Column<Guid>(type: "uuid", nullable: false),
                DueDate = table.Column<DateOnly>(type: "date", nullable: false),
                Kind = table.Column<int>(type: "integer", nullable: false),
                SentAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                SentTo = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BillingNotices", x => x.Id);
                table.ForeignKey(
                    name: "FK_BillingNotices_Stores_StoreId",
                    column: x => x.StoreId,
                    principalTable: "Stores",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "PlatformSettings",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false),
                PixKey = table.Column<string>(type: "character varying(77)", maxLength: 77, nullable: true),
                PixName = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                PixCity = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                SupportWhatsApp = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PlatformSettings", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "StorePayments",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                StoreId = table.Column<Guid>(type: "uuid", nullable: false),
                PaidAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                Amount = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: false),
                Plan = table.Column<int>(type: "integer", nullable: false),
                BillingCycle = table.Column<int>(type: "integer", nullable: false),
                PreviousDueDate = table.Column<DateOnly>(type: "date", nullable: true),
                NewDueDate = table.Column<DateOnly>(type: "date", nullable: false),
                RecordedBy = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_StorePayments", x => x.Id);
                table.ForeignKey(
                    name: "FK_StorePayments_Stores_StoreId",
                    column: x => x.StoreId,
                    principalTable: "Stores",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_BillingNotices_StoreId_DueDate_Kind",
            table: "BillingNotices",
            columns: new[] { "StoreId", "DueDate", "Kind" });

        migrationBuilder.CreateIndex(
            name: "IX_StorePayments_StoreId_PaidAt",
            table: "StorePayments",
            columns: new[] { "StoreId", "PaidAt" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "BillingNotices");

        migrationBuilder.DropTable(
            name: "PlatformSettings");

        migrationBuilder.DropTable(
            name: "StorePayments");

        migrationBuilder.DropColumn(
            name: "NextDueDate",
            table: "Stores");
    }
}
