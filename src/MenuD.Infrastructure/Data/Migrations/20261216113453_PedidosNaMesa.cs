using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SeuMenu.Infrastructure.Data.Migrations;

/// <inheritdoc />
public partial class _20261216113453_PedidosNaMesa : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "AcceptsDineIn",
            table: "Stores",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<int>(
            name: "TableCount",
            table: "Stores",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<string>(
            name: "TableNumber",
            table: "Orders",
            type: "character varying(10)",
            maxLength: 10,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "AcceptsDineIn",
            table: "Stores");

        migrationBuilder.DropColumn(
            name: "TableCount",
            table: "Stores");

        migrationBuilder.DropColumn(
            name: "TableNumber",
            table: "Orders");
    }
}
