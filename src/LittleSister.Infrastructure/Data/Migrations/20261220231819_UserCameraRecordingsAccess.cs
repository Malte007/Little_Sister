using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LittleSister.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class UserCameraRecordingsAccess : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Das Aufnahme-Recht gilt jetzt pro Kamera und nicht mehr pro Benutzer.
            migrationBuilder.AddColumn<bool>(
                name: "CanViewRecordings",
                table: "UserCameraAccess",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            // Alte Einstellung für alle Kameras von diesem Benutzer übernehmen.
            migrationBuilder.Sql(
                """
                UPDATE "UserCameraAccess"
                SET "CanViewRecordings" = COALESCE((
                    SELECT "CanViewRecordings"
                    FROM "AspNetUsers"
                    WHERE "AspNetUsers"."Id" = "UserCameraAccess"."UserId"
                ), 0);
                """);

            migrationBuilder.DropColumn(
                name: "CanViewRecordings",
                table: "AspNetUsers");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "CanViewRecordings",
                table: "AspNetUsers",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            // Beim Zurückgehen gilt: Aufnahmen erlaubt, wenn eine Kamera es erlaubt hat.
            migrationBuilder.Sql(
                """
                UPDATE "AspNetUsers"
                SET "CanViewRecordings" = COALESCE((
                    SELECT MAX("UserCameraAccess"."CanViewRecordings")
                    FROM "UserCameraAccess"
                    WHERE "UserCameraAccess"."UserId" = "AspNetUsers"."Id"
                ), 1);
                """);

            migrationBuilder.DropColumn(
                name: "CanViewRecordings",
                table: "UserCameraAccess");
        }
    }
}
