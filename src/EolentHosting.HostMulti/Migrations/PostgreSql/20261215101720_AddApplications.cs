using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EolentHosting.HostMulti.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class AddApplications : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "applications_applications",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Slug = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Server = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    TenancyMode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    SignInMode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    MemoryMegabytes = table.Column<int>(type: "integer", nullable: false),
                    WantedState = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    ObservedState = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    ObservedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SettingsChangedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SettingsDeployedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RemovedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_applications_applications", x => x.Id);
                    table.CheckConstraint("CK_applications_applications_MemoryMegabytes", "\"MemoryMegabytes\" BETWEEN 128 AND 16384");
                    table.CheckConstraint("CK_applications_applications_ObservedState", "\"ObservedState\" IN ('None', 'Starting', 'Running', 'Unhealthy', 'Stopped', 'Unknown')");
                    table.CheckConstraint("CK_applications_applications_RemovedAt", "\"RemovedAt\" IS NULL OR \"WantedState\" = 'Removed'");
                    table.CheckConstraint("CK_applications_applications_SignInMode", "\"SignInMode\" IN ('Oidc', 'Own')");
                    table.CheckConstraint("CK_applications_applications_TenancyMode", "\"TenancyMode\" IN ('Single', 'Multi')");
                    table.CheckConstraint("CK_applications_applications_WantedState", "\"WantedState\" IN ('Running', 'Stopped', 'Removed')");
                });

            migrationBuilder.CreateTable(
                name: "applications_domains",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    ApplicationId = table.Column<Guid>(type: "uuid", nullable: false),
                    HostName = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: false),
                    State = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    IsPrimary = table.Column<bool>(type: "boolean", nullable: true),
                    CheckedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CheckNote = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    ChecksEndAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_applications_domains", x => x.Id);
                    table.CheckConstraint("CK_applications_domains_IsPrimary", "\"IsPrimary\" IS NULL OR \"IsPrimary\"");
                    table.CheckConstraint("CK_applications_domains_State", "\"State\" IN ('Pending', 'Active')");
                    table.ForeignKey(
                        name: "FK_applications_domains_applications_applications_ApplicationId",
                        column: x => x.ApplicationId,
                        principalTable: "applications_applications",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "applications_secrets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    ApplicationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ValueSecret = table.Column<string>(type: "text", nullable: false),
                    Generated = table.Column<bool>(type: "boolean", nullable: false),
                    SetAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_applications_secrets", x => x.Id);
                    table.ForeignKey(
                        name: "FK_applications_secrets_applications_applications_ApplicationId",
                        column: x => x.ApplicationId,
                        principalTable: "applications_applications",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "applications_settings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    ApplicationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Value = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_applications_settings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_applications_settings_applications_applications_Application~",
                        column: x => x.ApplicationId,
                        principalTable: "applications_applications",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_applications_applications_TenantId",
                table: "applications_applications",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_applications_applications_TenantId_CreatedAt",
                table: "applications_applications",
                columns: new[] { "TenantId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_applications_applications_TenantId_Slug",
                table: "applications_applications",
                columns: new[] { "TenantId", "Slug" },
                unique: true,
                filter: "\"RemovedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_applications_domains_ApplicationId",
                table: "applications_domains",
                column: "ApplicationId");

            migrationBuilder.CreateIndex(
                name: "IX_applications_domains_TenantId",
                table: "applications_domains",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_applications_domains_TenantId_ApplicationId_IsPrimary",
                table: "applications_domains",
                columns: new[] { "TenantId", "ApplicationId", "IsPrimary" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_applications_domains_TenantId_HostName",
                table: "applications_domains",
                columns: new[] { "TenantId", "HostName" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_applications_secrets_ApplicationId",
                table: "applications_secrets",
                column: "ApplicationId");

            migrationBuilder.CreateIndex(
                name: "IX_applications_secrets_TenantId",
                table: "applications_secrets",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_applications_secrets_TenantId_ApplicationId_Name",
                table: "applications_secrets",
                columns: new[] { "TenantId", "ApplicationId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_applications_settings_ApplicationId",
                table: "applications_settings",
                column: "ApplicationId");

            migrationBuilder.CreateIndex(
                name: "IX_applications_settings_TenantId",
                table: "applications_settings",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_applications_settings_TenantId_ApplicationId_Name",
                table: "applications_settings",
                columns: new[] { "TenantId", "ApplicationId", "Name" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "applications_domains");

            migrationBuilder.DropTable(
                name: "applications_secrets");

            migrationBuilder.DropTable(
                name: "applications_settings");

            migrationBuilder.DropTable(
                name: "applications_applications");
        }
    }
}
