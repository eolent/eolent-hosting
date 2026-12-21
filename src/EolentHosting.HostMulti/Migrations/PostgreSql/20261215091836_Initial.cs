using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EolentHosting.HostMulti.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "eolent_audit_entries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ActorType = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ActorId = table.Column<Guid>(type: "uuid", nullable: true),
                    OnBehalfOfId = table.Column<Guid>(type: "uuid", nullable: true),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Operation = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ResourceType = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ResourceId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    TraceId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Json = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_eolent_audit_entries", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "eolent_audit_host_entries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ActorType = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ActorId = table.Column<Guid>(type: "uuid", nullable: true),
                    OnBehalfOfId = table.Column<Guid>(type: "uuid", nullable: true),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Operation = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ResourceType = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ResourceId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    TraceId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Json = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_eolent_audit_host_entries", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "eolent_host_setting_values",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Value = table.Column<string>(type: "text", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_eolent_host_setting_values", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "eolent_idempotency",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Subject = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Key = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    RequestHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Completed = table.Column<bool>(type: "boolean", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    ContentType = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Location = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    ETag = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Body = table.Column<byte[]>(type: "bytea", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_eolent_idempotency", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "eolent_outbox",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Type = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    Json = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DueAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    DeliveredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Dead = table.Column<bool>(type: "boolean", nullable: false),
                    LastError = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_eolent_outbox", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "eolent_sequences",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Current = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_eolent_sequences", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "eolent_setting_values",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Value = table.Column<string>(type: "text", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_eolent_setting_values", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "identity_group_roles",
                columns: table => new
                {
                    PrincipalId = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Roles = table.Column<string>(type: "text", nullable: false),
                    IssuedAt = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_identity_group_roles", x => x.PrincipalId);
                });

            migrationBuilder.CreateTable(
                name: "identity_group_sightings",
                columns: table => new
                {
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Tokens = table.Column<long>(type: "bigint", nullable: false),
                    LastSeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_identity_group_sightings", x => new { x.Kind, x.Name });
                });

            migrationBuilder.CreateTable(
                name: "identity_host_group_roles",
                columns: table => new
                {
                    OperatorId = table.Column<Guid>(type: "uuid", nullable: false),
                    Roles = table.Column<string>(type: "text", nullable: false),
                    IssuedAt = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_identity_host_group_roles", x => x.OperatorId);
                });

            migrationBuilder.CreateTable(
                name: "identity_host_operators",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Issuer = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Subject = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    DisplayName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    LastSeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_identity_host_operators", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "identity_host_role_assignments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OperatorId = table.Column<Guid>(type: "uuid", nullable: false),
                    RoleId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    FromGroups = table.Column<bool>(type: "boolean", nullable: false),
                    GroupsOnly = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_identity_host_role_assignments", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "identity_host_role_grants",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RoleId = table.Column<Guid>(type: "uuid", nullable: false),
                    Permission = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_identity_host_role_grants", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "identity_host_roles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    NormalizedName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    IsAdministrator = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_identity_host_roles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "identity_principals",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Issuer = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Subject = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    DisplayName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    LastSeenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_identity_principals", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "identity_role_assignments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    PrincipalId = table.Column<Guid>(type: "uuid", nullable: false),
                    RoleId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    FromGroups = table.Column<bool>(type: "boolean", nullable: false),
                    GroupsOnly = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_identity_role_assignments", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "identity_role_grants",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    RoleId = table.Column<Guid>(type: "uuid", nullable: false),
                    Permission = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_identity_role_grants", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "identity_roles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    NormalizedName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    IsAdministrator = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_identity_roles", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_eolent_audit_entries_ActorId",
                table: "eolent_audit_entries",
                column: "ActorId");

            migrationBuilder.CreateIndex(
                name: "IX_eolent_audit_entries_OccurredAt",
                table: "eolent_audit_entries",
                column: "OccurredAt");

            migrationBuilder.CreateIndex(
                name: "IX_eolent_audit_entries_ResourceType_ResourceId",
                table: "eolent_audit_entries",
                columns: new[] { "ResourceType", "ResourceId" });

            migrationBuilder.CreateIndex(
                name: "IX_eolent_audit_entries_TenantId",
                table: "eolent_audit_entries",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_eolent_audit_entries_TraceId",
                table: "eolent_audit_entries",
                column: "TraceId");

            migrationBuilder.CreateIndex(
                name: "IX_eolent_audit_host_entries_ActorId",
                table: "eolent_audit_host_entries",
                column: "ActorId");

            migrationBuilder.CreateIndex(
                name: "IX_eolent_audit_host_entries_OccurredAt",
                table: "eolent_audit_host_entries",
                column: "OccurredAt");

            migrationBuilder.CreateIndex(
                name: "IX_eolent_audit_host_entries_ResourceType_ResourceId",
                table: "eolent_audit_host_entries",
                columns: new[] { "ResourceType", "ResourceId" });

            migrationBuilder.CreateIndex(
                name: "IX_eolent_audit_host_entries_TraceId",
                table: "eolent_audit_host_entries",
                column: "TraceId");

            migrationBuilder.CreateIndex(
                name: "ux_eolent_host_setting_values_name",
                table: "eolent_host_setting_values",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_eolent_idempotency_ExpiresAt",
                table: "eolent_idempotency",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_eolent_idempotency_TenantId",
                table: "eolent_idempotency",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_eolent_idempotency_TenantId_Subject_Key",
                table: "eolent_idempotency",
                columns: new[] { "TenantId", "Subject", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_eolent_outbox_Dead_DeliveredAt_DueAt",
                table: "eolent_outbox",
                columns: new[] { "Dead", "DeliveredAt", "DueAt" });

            migrationBuilder.CreateIndex(
                name: "IX_eolent_sequences_TenantId",
                table: "eolent_sequences",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_eolent_sequences_TenantId_Key",
                table: "eolent_sequences",
                columns: new[] { "TenantId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_eolent_setting_values_TenantId",
                table: "eolent_setting_values",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "ux_eolent_setting_values_name",
                table: "eolent_setting_values",
                columns: new[] { "TenantId", "Name", "UserId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_identity_group_roles_TenantId",
                table: "identity_group_roles",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_identity_group_sightings_UpdatedAt",
                table: "identity_group_sightings",
                column: "UpdatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_identity_host_operators_CreatedAt",
                table: "identity_host_operators",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_identity_host_operators_Issuer_Subject",
                table: "identity_host_operators",
                columns: new[] { "Issuer", "Subject" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_identity_host_role_assignments_OperatorId_RoleId",
                table: "identity_host_role_assignments",
                columns: new[] { "OperatorId", "RoleId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_identity_host_role_assignments_RoleId",
                table: "identity_host_role_assignments",
                column: "RoleId");

            migrationBuilder.CreateIndex(
                name: "IX_identity_host_role_grants_RoleId_Permission",
                table: "identity_host_role_grants",
                columns: new[] { "RoleId", "Permission" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_identity_host_roles_CreatedAt",
                table: "identity_host_roles",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_identity_host_roles_NormalizedName",
                table: "identity_host_roles",
                column: "NormalizedName",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_identity_principals_TenantId",
                table: "identity_principals",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_identity_principals_TenantId_CreatedAt",
                table: "identity_principals",
                columns: new[] { "TenantId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_identity_principals_TenantId_Email",
                table: "identity_principals",
                columns: new[] { "TenantId", "Email" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_identity_principals_TenantId_Issuer_Subject",
                table: "identity_principals",
                columns: new[] { "TenantId", "Issuer", "Subject" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_identity_role_assignments_PrincipalId_RoleId",
                table: "identity_role_assignments",
                columns: new[] { "PrincipalId", "RoleId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_identity_role_assignments_RoleId",
                table: "identity_role_assignments",
                column: "RoleId");

            migrationBuilder.CreateIndex(
                name: "IX_identity_role_assignments_TenantId",
                table: "identity_role_assignments",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_identity_role_grants_RoleId_Permission",
                table: "identity_role_grants",
                columns: new[] { "RoleId", "Permission" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_identity_role_grants_TenantId",
                table: "identity_role_grants",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_identity_roles_TenantId",
                table: "identity_roles",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_identity_roles_TenantId_CreatedAt",
                table: "identity_roles",
                columns: new[] { "TenantId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_identity_roles_TenantId_NormalizedName",
                table: "identity_roles",
                columns: new[] { "TenantId", "NormalizedName" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "eolent_audit_entries");

            migrationBuilder.DropTable(
                name: "eolent_audit_host_entries");

            migrationBuilder.DropTable(
                name: "eolent_host_setting_values");

            migrationBuilder.DropTable(
                name: "eolent_idempotency");

            migrationBuilder.DropTable(
                name: "eolent_outbox");

            migrationBuilder.DropTable(
                name: "eolent_sequences");

            migrationBuilder.DropTable(
                name: "eolent_setting_values");

            migrationBuilder.DropTable(
                name: "identity_group_roles");

            migrationBuilder.DropTable(
                name: "identity_group_sightings");

            migrationBuilder.DropTable(
                name: "identity_host_group_roles");

            migrationBuilder.DropTable(
                name: "identity_host_operators");

            migrationBuilder.DropTable(
                name: "identity_host_role_assignments");

            migrationBuilder.DropTable(
                name: "identity_host_role_grants");

            migrationBuilder.DropTable(
                name: "identity_host_roles");

            migrationBuilder.DropTable(
                name: "identity_principals");

            migrationBuilder.DropTable(
                name: "identity_role_assignments");

            migrationBuilder.DropTable(
                name: "identity_role_grants");

            migrationBuilder.DropTable(
                name: "identity_roles");
        }
    }
}
