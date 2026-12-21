using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MenuD.Infrastructure.Data.Migrations;

/// <inheritdoc />
public partial class _20261221232116_AvisoNoCelular : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "VapidPrivateKey",
            table: "PlatformSettings",
            type: "character varying(100)",
            maxLength: 100,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "VapidPublicKey",
            table: "PlatformSettings",
            type: "character varying(100)",
            maxLength: 100,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "PushSubscriptions",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                StoreId = table.Column<Guid>(type: "uuid", nullable: false),
                Endpoint = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                P256dh = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                Auth = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                Device = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PushSubscriptions", x => x.Id);
                table.ForeignKey(
                    name: "FK_PushSubscriptions_Stores_StoreId",
                    column: x => x.StoreId,
                    principalTable: "Stores",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_PushSubscriptions_Endpoint",
            table: "PushSubscriptions",
            column: "Endpoint",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_PushSubscriptions_StoreId",
            table: "PushSubscriptions",
            column: "StoreId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "PushSubscriptions");

        migrationBuilder.DropColumn(
            name: "VapidPrivateKey",
            table: "PlatformSettings");

        migrationBuilder.DropColumn(
            name: "VapidPublicKey",
            table: "PlatformSettings");
    }
}
