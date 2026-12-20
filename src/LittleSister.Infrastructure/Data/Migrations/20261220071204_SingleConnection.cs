using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LittleSister.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class SingleConnection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Auch vorhandene Kameras laufen ab jetzt über eine einzige Verbindung (go2rtc), Issue #59
            migrationBuilder.AddColumn<bool>(
                name: "SingleConnection",
                table: "Cameras",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SingleConnection",
                table: "Cameras");
        }
    }
}
