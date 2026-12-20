using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EolentHosting.Login.Migrations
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
                name: "eolent_job_active",
                columns: table => new
                {
                    Job = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    TenantKey = table.Column<Guid>(type: "uuid", nullable: false),
                    RunId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_eolent_job_active", x => new { x.Job, x.TenantKey });
                });

            migrationBuilder.CreateTable(
                name: "eolent_job_holidays",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    Calendar = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_eolent_job_holidays", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "eolent_job_runs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Job = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    TenantKey = table.Column<Guid>(type: "uuid", nullable: false),
                    ScheduledAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Trigger = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    StartedByType = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    StartedById = table.Column<Guid>(type: "uuid", nullable: true),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Attempt = table.Column<int>(type: "integer", nullable: false),
                    MaxAttempts = table.Column<int>(type: "integer", nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FinishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    NextAttemptAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    HeartbeatAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Owner = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Traceparent = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    IdempotencyKey = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_eolent_job_runs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "eolent_job_schedules",
                columns: table => new
                {
                    Job = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    TenantKey = table.Column<Guid>(type: "uuid", nullable: false),
                    KnownSince = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Cursor = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Paused = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_eolent_job_schedules", x => new { x.Job, x.TenantKey });
                });

            migrationBuilder.CreateTable(
                name: "eolent_mail_messages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantKey = table.Column<Guid>(type: "uuid", nullable: false),
                    Key = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    RecipientsJson = table.Column<string>(type: "text", nullable: true),
                    Subject = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    Text = table.Column<string>(type: "text", nullable: true),
                    Html = table.Column<string>(type: "text", nullable: true),
                    ReplyTo = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                    CcJson = table.Column<string>(type: "text", nullable: true),
                    BccJson = table.Column<string>(type: "text", nullable: true),
                    AttachmentsJson = table.Column<string>(type: "text", nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    NextAttemptAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    HeldUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    EndedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastReason = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    RecipientCount = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_eolent_mail_messages", x => x.Id);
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
                name: "IX_eolent_job_holidays_TenantId",
                table: "eolent_job_holidays",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_eolent_job_holidays_TenantId_Calendar_Date",
                table: "eolent_job_holidays",
                columns: new[] { "TenantId", "Calendar", "Date" });

            migrationBuilder.CreateIndex(
                name: "IX_eolent_job_runs_FinishedAt",
                table: "eolent_job_runs",
                column: "FinishedAt");

            migrationBuilder.CreateIndex(
                name: "IX_eolent_job_runs_Status_NextAttemptAt",
                table: "eolent_job_runs",
                columns: new[] { "Status", "NextAttemptAt" });

            migrationBuilder.CreateIndex(
                name: "IX_eolent_job_runs_TenantKey_ScheduledAt",
                table: "eolent_job_runs",
                columns: new[] { "TenantKey", "ScheduledAt" });

            migrationBuilder.CreateIndex(
                name: "ux_eolent_job_runs_occurrence",
                table: "eolent_job_runs",
                columns: new[] { "Job", "TenantKey", "ScheduledAt" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_eolent_mail_messages_due",
                table: "eolent_mail_messages",
                columns: new[] { "Status", "NextAttemptAt" });

            migrationBuilder.CreateIndex(
                name: "ix_eolent_mail_messages_ended",
                table: "eolent_mail_messages",
                column: "EndedAt");

            migrationBuilder.CreateIndex(
                name: "ux_eolent_mail_messages_key",
                table: "eolent_mail_messages",
                columns: new[] { "TenantKey", "Key" },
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
                name: "eolent_job_active");

            migrationBuilder.DropTable(
                name: "eolent_job_holidays");

            migrationBuilder.DropTable(
                name: "eolent_job_runs");

            migrationBuilder.DropTable(
                name: "eolent_job_schedules");

            migrationBuilder.DropTable(
                name: "eolent_mail_messages");

            migrationBuilder.DropTable(
                name: "eolent_outbox");

            migrationBuilder.DropTable(
                name: "eolent_sequences");

            migrationBuilder.DropTable(
                name: "eolent_setting_values");
        }
    }
}
