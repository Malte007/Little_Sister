using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LittleSister.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AiDetection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // KI-Erkennung: ab Werk aus; bestehende Kameras erhalten die Startwerte aus dem Pflichtenheft
            migrationBuilder.AddColumn<string>(
                name: "AiDevice",
                table: "SystemSettings",
                type: "TEXT",
                maxLength: 20,
                nullable: false,
                defaultValue: "Auto");

            migrationBuilder.AddColumn<bool>(
                name: "AiEnabled",
                table: "SystemSettings",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "AiModelId",
                table: "SystemSettings",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AiFramesPerSecond",
                table: "Cameras",
                type: "INTEGER",
                nullable: false,
                defaultValue: 2);

            migrationBuilder.AddColumn<int>(
                name: "AiMinOverlapPercent",
                table: "Cameras",
                type: "INTEGER",
                nullable: false,
                defaultValue: 30);

            migrationBuilder.AddColumn<string>(
                name: "AiObjects",
                table: "Cameras",
                type: "TEXT",
                maxLength: 2000,
                nullable: false,
                defaultValue: "person,car,truck,bus,motorcycle,bicycle");

            migrationBuilder.AddColumn<string>(
                name: "AiSensitivity",
                table: "Cameras",
                type: "TEXT",
                maxLength: 20,
                nullable: false,
                defaultValue: "Medium");

            migrationBuilder.AddColumn<bool>(
                name: "AiUseMainStream",
                table: "Cameras",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AiDevice",
                table: "SystemSettings");

            migrationBuilder.DropColumn(
                name: "AiEnabled",
                table: "SystemSettings");

            migrationBuilder.DropColumn(
                name: "AiModelId",
                table: "SystemSettings");

            migrationBuilder.DropColumn(
                name: "AiFramesPerSecond",
                table: "Cameras");

            migrationBuilder.DropColumn(
                name: "AiMinOverlapPercent",
                table: "Cameras");

            migrationBuilder.DropColumn(
                name: "AiObjects",
                table: "Cameras");

            migrationBuilder.DropColumn(
                name: "AiSensitivity",
                table: "Cameras");

            migrationBuilder.DropColumn(
                name: "AiUseMainStream",
                table: "Cameras");
        }
    }
}
