using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EolentHosting.HostMulti.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class AddUploads : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "applications_uploads",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    ApplicationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Bytes = table.Column<long>(type: "bigint", nullable: false),
                    EolentVersion = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    HasWeb = table.Column<bool>(type: "boolean", nullable: false),
                    UnusedFiles = table.Column<string[]>(type: "text[]", nullable: false),
                    RequestedBySubject = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DeletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_applications_uploads", x => x.Id);
                    table.CheckConstraint("CK_applications_uploads_Bytes", "\"Bytes\" > 0");
                    table.ForeignKey(
                        name: "FK_applications_uploads_applications_applications_ApplicationId",
                        column: x => x.ApplicationId,
                        principalTable: "applications_applications",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_applications_uploads_ApplicationId",
                table: "applications_uploads",
                column: "ApplicationId");

            migrationBuilder.CreateIndex(
                name: "IX_applications_uploads_TenantId",
                table: "applications_uploads",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_applications_uploads_TenantId_ApplicationId_Sha256",
                table: "applications_uploads",
                columns: new[] { "TenantId", "ApplicationId", "Sha256" },
                unique: true,
                filter: "\"DeletedAt\" IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "applications_uploads");
        }
    }
}
