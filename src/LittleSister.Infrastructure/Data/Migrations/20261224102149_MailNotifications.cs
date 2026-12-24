using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LittleSister.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class MailNotifications : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "MailBcc",
                table: "SystemSettings",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "MailDrawBoxes",
                table: "SystemSettings",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "MailEnabled",
                table: "SystemSettings",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "MailFrom",
                table: "SystemSettings",
                type: "TEXT",
                maxLength: 254,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MailLockMinutes",
                table: "SystemSettings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 5);

            migrationBuilder.AddColumn<string>(
                name: "SmtpHost",
                table: "SystemSettings",
                type: "TEXT",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SmtpPort",
                table: "SystemSettings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 587);

            migrationBuilder.AddColumn<string>(
                name: "SmtpProtectedPassword",
                table: "SystemSettings",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SmtpSecurity",
                table: "SystemSettings",
                type: "TEXT",
                maxLength: 20,
                nullable: false,
                defaultValue: "Auto");

            migrationBuilder.AddColumn<string>(
                name: "SmtpUsername",
                table: "SystemSettings",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "MailAllowed",
                table: "AspNetUsers",
                type: "INTEGER",
                nullable: false,
                defaultValue: true); // Bestehende Benutzer: aktiv, sobald eine Adresse eingetragen ist

            migrationBuilder.AddColumn<bool>(
                name: "MailEnabled",
                table: "AspNetUsers",
                type: "INTEGER",
                nullable: false,
                defaultValue: true); // Bestehende Benutzer: aktiv, sobald eine Adresse eingetragen ist

            migrationBuilder.CreateTable(
                name: "UserMutedCameras",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CameraId = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserMutedCameras", x => new { x.UserId, x.CameraId });
                    table.ForeignKey(
                        name: "FK_UserMutedCameras_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_UserMutedCameras_Cameras_CameraId",
                        column: x => x.CameraId,
                        principalTable: "Cameras",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_UserMutedCameras_CameraId",
                table: "UserMutedCameras",
                column: "CameraId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "UserMutedCameras");

            migrationBuilder.DropColumn(
                name: "MailBcc",
                table: "SystemSettings");

            migrationBuilder.DropColumn(
                name: "MailDrawBoxes",
                table: "SystemSettings");

            migrationBuilder.DropColumn(
                name: "MailEnabled",
                table: "SystemSettings");

            migrationBuilder.DropColumn(
                name: "MailFrom",
                table: "SystemSettings");

            migrationBuilder.DropColumn(
                name: "MailLockMinutes",
                table: "SystemSettings");

            migrationBuilder.DropColumn(
                name: "SmtpHost",
                table: "SystemSettings");

            migrationBuilder.DropColumn(
                name: "SmtpPort",
                table: "SystemSettings");

            migrationBuilder.DropColumn(
                name: "SmtpProtectedPassword",
                table: "SystemSettings");

            migrationBuilder.DropColumn(
                name: "SmtpSecurity",
                table: "SystemSettings");

            migrationBuilder.DropColumn(
                name: "SmtpUsername",
                table: "SystemSettings");

            migrationBuilder.DropColumn(
                name: "MailAllowed",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "MailEnabled",
                table: "AspNetUsers");
        }
    }
}
