using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LittleSister.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AiExternal : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AiEngine",
                table: "SystemSettings",
                type: "TEXT",
                maxLength: 20,
                nullable: false,
                defaultValue: "Builtin");

            migrationBuilder.AddColumn<string>(
                name: "AiExternalModel",
                table: "SystemSettings",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AiExternalUrl",
                table: "SystemSettings",
                type: "TEXT",
                maxLength: 500,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AiEngine",
                table: "SystemSettings");

            migrationBuilder.DropColumn(
                name: "AiExternalModel",
                table: "SystemSettings");

            migrationBuilder.DropColumn(
                name: "AiExternalUrl",
                table: "SystemSettings");
        }
    }
}
