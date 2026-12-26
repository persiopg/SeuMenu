using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MenuD.Infrastructure.Data.Migrations;

/// <inheritdoc />
public partial class _20261221214728_DadosDoCliente : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Phone",
            table: "Customers",
            type: "character varying(30)",
            maxLength: 30,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "CustomerAddresses",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                CustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                Label = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                Address_Street = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                Address_Number = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                Address_Complement = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                Address_Neighborhood = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                Address_Reference = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                Address_ZipCode = table.Column<string>(type: "character varying(9)", maxLength: 9, nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CustomerAddresses", x => x.Id);
                table.ForeignKey(
                    name: "FK_CustomerAddresses_Customers_CustomerId",
                    column: x => x.CustomerId,
                    principalTable: "Customers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_CustomerAddresses_CustomerId",
            table: "CustomerAddresses",
            column: "CustomerId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "CustomerAddresses");

        migrationBuilder.DropColumn(
            name: "Phone",
            table: "Customers");
    }
}
