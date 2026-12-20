using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LittleSister.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class UserRecordingsAccess : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Benutzer aus alten Versionen durften Aufnahmen sehen. Das bleibt so.
            // Neue Betrachter bekommen das Recht nur, wenn ein Admin es auswählt.
            migrationBuilder.AddColumn<bool>(
                name: "CanViewRecordings",
                table: "AspNetUsers",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CanViewRecordings",
                table: "AspNetUsers");
        }
    }
}
