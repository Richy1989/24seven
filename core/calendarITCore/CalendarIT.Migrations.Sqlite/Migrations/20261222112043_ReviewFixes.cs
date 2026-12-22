using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CalendarIT.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class ReviewFixes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "KeptICal",
                table: "Tasks",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ResourceName",
                table: "Tasks",
                type: "TEXT",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "RetryUntilUtc",
                table: "NotificationLogs",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "InvitationStampUtc",
                table: "Events",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "KeptICal",
                table: "Events",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RDates",
                table: "Events",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ReminderCheckUtc",
                table: "Events",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ResourceName",
                table: "Events",
                type: "TEXT",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "InvitationSequence",
                table: "DeletedResources",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ResourceName",
                table: "DeletedResources",
                type: "TEXT",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsGroup",
                table: "Contacts",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "VCardLength",
                table: "Contacts",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "AppliedOps",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    OpId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Fingerprint = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Versions = table.Column<string>(type: "TEXT", nullable: true),
                    AppliedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppliedOps", x => new { x.UserId, x.OpId });
                    table.ForeignKey(
                        name: "FK_AppliedOps_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "JobStates",
                columns: table => new
                {
                    Name = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    LastRunUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JobStates", x => x.Name);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Tasks_CalendarId_ResourceName",
                table: "Tasks",
                columns: new[] { "CalendarId", "ResourceName" },
                unique: true,
                filter: "\"ResourceName\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_NotificationLogs_RetryUntilUtc",
                table: "NotificationLogs",
                column: "RetryUntilUtc");

            migrationBuilder.CreateIndex(
                name: "IX_Events_CalendarId_ResourceName",
                table: "Events",
                columns: new[] { "CalendarId", "ResourceName" },
                unique: true,
                filter: "\"ResourceName\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_DeletedResources_Uid",
                table: "DeletedResources",
                column: "Uid");

            migrationBuilder.CreateIndex(
                name: "IX_AppliedOps_AppliedAtUtc",
                table: "AppliedOps",
                column: "AppliedAtUtc");

            // Contacts stored before these columns existed: their size, and which are groups.
            migrationBuilder.Sql("""
                UPDATE "Contacts" SET
                    "VCardLength" = length("VCard"),
                    "IsGroup" = ("VCard" LIKE '%' || char(10) || 'KIND:group%' OR "VCard" LIKE '%' || char(10) || 'X-ADDRESSBOOKSERVER-KIND:group%');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AppliedOps");

            migrationBuilder.DropTable(
                name: "JobStates");

            migrationBuilder.DropIndex(
                name: "IX_Tasks_CalendarId_ResourceName",
                table: "Tasks");

            migrationBuilder.DropIndex(
                name: "IX_NotificationLogs_RetryUntilUtc",
                table: "NotificationLogs");

            migrationBuilder.DropIndex(
                name: "IX_Events_CalendarId_ResourceName",
                table: "Events");

            migrationBuilder.DropIndex(
                name: "IX_DeletedResources_Uid",
                table: "DeletedResources");

            migrationBuilder.DropColumn(
                name: "KeptICal",
                table: "Tasks");

            migrationBuilder.DropColumn(
                name: "ResourceName",
                table: "Tasks");

            migrationBuilder.DropColumn(
                name: "RetryUntilUtc",
                table: "NotificationLogs");

            migrationBuilder.DropColumn(
                name: "InvitationStampUtc",
                table: "Events");

            migrationBuilder.DropColumn(
                name: "KeptICal",
                table: "Events");

            migrationBuilder.DropColumn(
                name: "RDates",
                table: "Events");

            migrationBuilder.DropColumn(
                name: "ReminderCheckUtc",
                table: "Events");

            migrationBuilder.DropColumn(
                name: "ResourceName",
                table: "Events");

            migrationBuilder.DropColumn(
                name: "InvitationSequence",
                table: "DeletedResources");

            migrationBuilder.DropColumn(
                name: "ResourceName",
                table: "DeletedResources");

            migrationBuilder.DropColumn(
                name: "IsGroup",
                table: "Contacts");

            migrationBuilder.DropColumn(
                name: "VCardLength",
                table: "Contacts");
        }
    }
}
