using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MenuD.Infrastructure.Data.Migrations;

/// <inheritdoc />
public partial class _20261224141429_PagamentoECozinhaDoPedido : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "KitchenDoneAt",
            table: "Orders",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "PaidAt",
            table: "Orders",
            type: "timestamp with time zone",
            nullable: true);

        // Pedidos de mesa já concluídos antes desta versão contam como pagos: sem isso, todos virariam contas abertas.
        // Fulfillment 2 = mesa, Status 2 = concluído.
        migrationBuilder.Sql("""UPDATE "Orders" SET "PaidAt" = "CreatedAt" WHERE "Fulfillment" = 2 AND "Status" = 2;""");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "KitchenDoneAt",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "PaidAt",
            table: "Orders");
    }
}
