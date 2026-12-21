using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MenuD.Infrastructure.Data.Migrations;

/// <inheritdoc />
public partial class _20261221010840_TelefoneDoCliente : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "PhoneKey",
            table: "Orders",
            type: "character varying(15)",
            maxLength: 15,
            nullable: true);

        // Pedidos antigos entram no histórico: mesma regra de CustomerHabits.PhoneKey.
        migrationBuilder.Sql("""
            UPDATE "Orders" AS o SET "PhoneKey" = k.key
            FROM (
                SELECT "Id", CASE WHEN length(d) IN (12, 13) AND d LIKE '55%' THEN substr(d, 3) ELSE d END AS key
                FROM (SELECT "Id", ltrim(regexp_replace("CustomerPhone", '[^0-9]', '', 'g'), '0') AS d FROM "Orders") x
            ) k
            WHERE k."Id" = o."Id" AND length(k.key) BETWEEN 10 AND 15;
            """);

        migrationBuilder.CreateIndex(
            name: "IX_Orders_StoreId_PhoneKey_Number",
            table: "Orders",
            columns: new[] { "StoreId", "PhoneKey", "Number" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Orders_StoreId_PhoneKey_Number",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "PhoneKey",
            table: "Orders");
    }
}
