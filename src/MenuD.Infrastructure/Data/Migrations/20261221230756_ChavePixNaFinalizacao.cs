using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MenuD.Infrastructure.Data.Migrations;

/// <inheritdoc />
public partial class _20261221230756_ChavePixNaFinalizacao : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "ShowPixKey",
            table: "Stores",
            type: "boolean",
            nullable: false,
            defaultValue: false);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "ShowPixKey",
            table: "Stores");
    }
}
