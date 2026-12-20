using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LittleSister.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class UserCameraAccess : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "UserCameraAccess",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CameraId = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserCameraAccess", x => new { x.UserId, x.CameraId });
                    table.ForeignKey(
                        name: "FK_UserCameraAccess_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_UserCameraAccess_Cameras_CameraId",
                        column: x => x.CameraId,
                        principalTable: "Cameras",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_UserCameraAccess_CameraId",
                table: "UserCameraAccess",
                column: "CameraId");

            // Betrachter aus alten Versionen behalten alle vorhandenen Kameras.
            // Neue Betrachter bekommen nur noch Kameras, die ein Admin auswählt.
            migrationBuilder.Sql(
                """
                INSERT INTO "UserCameraAccess" ("UserId", "CameraId")
                SELECT ur."UserId", c."Id"
                FROM "AspNetUserRoles" AS ur
                INNER JOIN "AspNetRoles" AS r ON r."Id" = ur."RoleId"
                CROSS JOIN "Cameras" AS c
                WHERE r."NormalizedName" = 'VIEWER';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "UserCameraAccess");
        }
    }
}
