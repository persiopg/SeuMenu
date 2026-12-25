using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MenuD.Infrastructure.Data.Migrations;

/// <inheritdoc />
public partial class _20261224170530_FuncoesDoPlanoCompleto : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "CreatedBy",
            table: "Orders",
            type: "character varying(120)",
            maxLength: 120,
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "FromSuggestion",
            table: "OrderItems",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "CustomerReminders",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                StoreId = table.Column<Guid>(type: "uuid", nullable: false),
                PhoneKey = table.Column<string>(type: "character varying(15)", maxLength: 15, nullable: false),
                SentAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                DoNotContact = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CustomerReminders", x => x.Id);
                table.ForeignKey(
                    name: "FK_CustomerReminders_Stores_StoreId",
                    column: x => x.StoreId,
                    principalTable: "Stores",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_CustomerReminders_StoreId_PhoneKey",
            table: "CustomerReminders",
            columns: new[] { "StoreId", "PhoneKey" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "CustomerReminders");

        migrationBuilder.DropColumn(
            name: "CreatedBy",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "FromSuggestion",
            table: "OrderItems");
    }
}
