using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EolentHosting.HostMulti.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class Alpha13 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "identity_department_members",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    DepartmentId = table.Column<Guid>(type: "uuid", nullable: false),
                    PrincipalId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_identity_department_members", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "identity_departments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    NormalizedName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_identity_departments", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_identity_department_members_TenantId",
                table: "identity_department_members",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_identity_department_members_TenantId_DepartmentId_Principal~",
                table: "identity_department_members",
                columns: new[] { "TenantId", "DepartmentId", "PrincipalId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_identity_department_members_TenantId_PrincipalId",
                table: "identity_department_members",
                columns: new[] { "TenantId", "PrincipalId" });

            migrationBuilder.CreateIndex(
                name: "IX_identity_departments_TenantId",
                table: "identity_departments",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_identity_departments_TenantId_CreatedAt",
                table: "identity_departments",
                columns: new[] { "TenantId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_identity_departments_TenantId_NormalizedName",
                table: "identity_departments",
                columns: new[] { "TenantId", "NormalizedName" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "identity_department_members");

            migrationBuilder.DropTable(
                name: "identity_departments");
        }
    }
}
