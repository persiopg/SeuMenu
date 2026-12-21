using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SeuMenu.Infrastructure.Data.Migrations;

/// <inheritdoc />
public partial class _20261218180906_PlanosDasLojas : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "BillingCycle",
            table: "Stores",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<int>(
            name: "Plan",
            table: "Stores",
            type: "integer",
            nullable: false,
            defaultValue: 3);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "BillingCycle",
            table: "Stores");

        migrationBuilder.DropColumn(
            name: "Plan",
            table: "Stores");
    }
}
