using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LittleSister.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class CameraLayout : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "HomeColumns",
                table: "SystemSettings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "GroupId",
                table: "Cameras",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "HiddenOnHome",
                table: "Cameras",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "SortOrder",
                table: "Cameras",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "TileSize", // vorhandene Kameras: normale Größe
                table: "Cameras",
                type: "TEXT",
                maxLength: 20,
                nullable: false,
                defaultValue: "Normal");

            migrationBuilder.CreateTable(
                name: "CameraGroups",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CameraGroups", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Cameras_GroupId",
                table: "Cameras",
                column: "GroupId");

            migrationBuilder.AddForeignKey(
                name: "FK_Cameras_CameraGroups_GroupId",
                table: "Cameras",
                column: "GroupId",
                principalTable: "CameraGroups",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Cameras_CameraGroups_GroupId",
                table: "Cameras");

            migrationBuilder.DropTable(
                name: "CameraGroups");

            migrationBuilder.DropIndex(
                name: "IX_Cameras_GroupId",
                table: "Cameras");

            migrationBuilder.DropColumn(
                name: "HomeColumns",
                table: "SystemSettings");

            migrationBuilder.DropColumn(
                name: "GroupId",
                table: "Cameras");

            migrationBuilder.DropColumn(
                name: "HiddenOnHome",
                table: "Cameras");

            migrationBuilder.DropColumn(
                name: "SortOrder",
                table: "Cameras");

            migrationBuilder.DropColumn(
                name: "TileSize",
                table: "Cameras");
        }
    }
}
