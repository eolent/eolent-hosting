using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EolentHosting.HostMulti.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class AddOperatorReport : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "DatabaseBytes",
                table: "applications_applications",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "KeyRingBytes",
                table: "applications_applications",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "applications_server_reports",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Server = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    ReportedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    MemoryTotalBytes = table.Column<long>(type: "bigint", nullable: false),
                    MemoryFreeBytes = table.Column<long>(type: "bigint", nullable: false),
                    LimitsMegabytes = table.Column<int>(type: "integer", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_applications_server_reports", x => x.Id);
                    table.CheckConstraint("CK_applications_server_reports_Memory", "\"MemoryTotalBytes\" >= 0 AND \"MemoryFreeBytes\" BETWEEN 0 AND \"MemoryTotalBytes\" AND \"LimitsMegabytes\" >= 0");
                });

            migrationBuilder.CreateIndex(
                name: "IX_applications_server_reports_TenantId",
                table: "applications_server_reports",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_applications_server_reports_TenantId_Server",
                table: "applications_server_reports",
                columns: new[] { "TenantId", "Server" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "applications_server_reports");

            migrationBuilder.DropColumn(
                name: "DatabaseBytes",
                table: "applications_applications");

            migrationBuilder.DropColumn(
                name: "KeyRingBytes",
                table: "applications_applications");
        }
    }
}
