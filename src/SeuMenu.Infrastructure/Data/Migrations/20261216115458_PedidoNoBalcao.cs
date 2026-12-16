using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SeuMenu.Infrastructure.Data.Migrations;

/// <inheritdoc />
public partial class _20261216115458_PedidoNoBalcao : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "Origin",
            table: "Orders",
            type: "integer",
            nullable: false,
            defaultValue: 0);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Origin",
            table: "Orders");
    }
}
