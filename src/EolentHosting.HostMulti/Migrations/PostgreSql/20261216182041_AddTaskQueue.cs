using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EolentHosting.HostMulti.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class AddTaskQueue : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_applications_uploads_ApplicationId",
                table: "applications_uploads");

            migrationBuilder.AddColumn<Guid>(
                name: "CurrentReleaseId",
                table: "applications_applications",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddUniqueConstraint(
                name: "AK_applications_uploads_ApplicationId_Id",
                table: "applications_uploads",
                columns: new[] { "ApplicationId", "Id" });

            migrationBuilder.CreateTable(
                name: "applications_releases",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    ApplicationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<int>(type: "integer", nullable: false),
                    UploadId = table.Column<Guid>(type: "uuid", nullable: false),
                    State = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    WebSettingsDigest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    HostImageDigest = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    WebImageDigest = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    LatestMigration = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    BuildStartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    BuildFinishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FailureCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    BuildLogTail = table.Column<string>(type: "character varying(64000)", maxLength: 64000, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_applications_releases", x => x.Id);
                    table.UniqueConstraint("AK_applications_releases_ApplicationId_Id", x => new { x.ApplicationId, x.Id });
                    table.CheckConstraint("CK_applications_releases_FailureCode", "(\"State\" = 'Failed') = (\"FailureCode\" IS NOT NULL)");
                    table.CheckConstraint("CK_applications_releases_HostImageDigest", "\"State\" NOT IN ('Built', 'Pruned') OR \"HostImageDigest\" IS NOT NULL");
                    table.CheckConstraint("CK_applications_releases_State", "\"State\" IN ('Waiting', 'Building', 'Built', 'Failed', 'Cancelled', 'Pruned')");
                    table.ForeignKey(
                        name: "FK_applications_releases_applications_applications_Application~",
                        column: x => x.ApplicationId,
                        principalTable: "applications_applications",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_applications_releases_applications_uploads_ApplicationId_Up~",
                        columns: x => new { x.ApplicationId, x.UploadId },
                        principalTable: "applications_uploads",
                        principalColumns: new[] { "ApplicationId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "applications_tasks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    ApplicationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Server = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Kind = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    SubjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequiresTaskId = table.Column<Guid>(type: "uuid", nullable: true),
                    State = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    ClaimToken = table.Column<Guid>(type: "uuid", nullable: true),
                    ClaimedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    HeartbeatAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FinishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CancelRequested = table.Column<bool>(type: "boolean", nullable: false),
                    FailureCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_applications_tasks", x => x.Id);
                    table.CheckConstraint("CK_applications_tasks_Claim", "\"State\" <> 'Running' OR (\"ClaimToken\" IS NOT NULL AND \"ClaimedAt\" IS NOT NULL AND \"HeartbeatAt\" IS NOT NULL)");
                    table.CheckConstraint("CK_applications_tasks_FinishedAt", "(\"State\" IN ('Succeeded', 'Failed', 'Cancelled', 'Lost')) = (\"FinishedAt\" IS NOT NULL)");
                    table.CheckConstraint("CK_applications_tasks_State", "\"State\" IN ('Queued', 'Running', 'Succeeded', 'Failed', 'Cancelled', 'Lost')");
                    table.ForeignKey(
                        name: "FK_applications_tasks_applications_applications_ApplicationId",
                        column: x => x.ApplicationId,
                        principalTable: "applications_applications",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_applications_tasks_applications_tasks_RequiresTaskId",
                        column: x => x.RequiresTaskId,
                        principalTable: "applications_tasks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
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
                name: "applications_deployments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    ApplicationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReleaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    PreviousReleaseId = table.Column<Guid>(type: "uuid", nullable: true),
                    Reason = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    State = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Step = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    StepTimes = table.Column<string>(type: "jsonb", nullable: false),
                    RequestedBySubject = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FinishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    InterruptionMilliseconds = table.Column<int>(type: "integer", nullable: true),
                    MigrationsApplied = table.Column<bool>(type: "boolean", nullable: true),
                    RestoredPrevious = table.Column<bool>(type: "boolean", nullable: false),
                    FailureCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    LogTail = table.Column<string>(type: "character varying(64000)", maxLength: 64000, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_applications_deployments", x => x.Id);
                    table.CheckConstraint("CK_applications_deployments_FailureCode", "(\"State\" = 'Failed') = (\"FailureCode\" IS NOT NULL)");
                    table.CheckConstraint("CK_applications_deployments_FinishedAt", "(\"State\" IN ('Succeeded', 'Failed', 'Cancelled', 'Superseded', 'Lost')) = (\"FinishedAt\" IS NOT NULL)");
                    table.CheckConstraint("CK_applications_deployments_Reason", "\"Reason\" IN ('Deploy', 'Rollback', 'Settings', 'Import')");
                    table.CheckConstraint("CK_applications_deployments_RestoredPrevious", "NOT \"RestoredPrevious\" OR \"State\" = 'Failed'");
                    table.CheckConstraint("CK_applications_deployments_State", "\"State\" IN ('Waiting', 'Running', 'Succeeded', 'Failed', 'Cancelled', 'Superseded', 'Lost')");
                    table.CheckConstraint("CK_applications_deployments_Step", "\"Step\" IS NULL OR \"Step\" IN ('Build', 'Backup', 'Migrate', 'Start', 'Confirm')");
                    table.ForeignKey(
                        name: "FK_applications_deployments_applications_applications_Applicat~",
                        column: x => x.ApplicationId,
                        principalTable: "applications_applications",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_applications_deployments_applications_releases_ApplicationI~",
                        columns: x => new { x.ApplicationId, x.PreviousReleaseId },
                        principalTable: "applications_releases",
                        principalColumns: new[] { "ApplicationId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_applications_deployments_applications_releases_Application~1",
                        columns: x => new { x.ApplicationId, x.ReleaseId },
                        principalTable: "applications_releases",
                        principalColumns: new[] { "ApplicationId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_applications_applications_Id_CurrentReleaseId",
                table: "applications_applications",
                columns: new[] { "Id", "CurrentReleaseId" });

            migrationBuilder.CreateIndex(
                name: "IX_applications_deployments_ApplicationId_PreviousReleaseId",
                table: "applications_deployments",
                columns: new[] { "ApplicationId", "PreviousReleaseId" });

            migrationBuilder.CreateIndex(
                name: "IX_applications_deployments_ApplicationId_ReleaseId",
                table: "applications_deployments",
                columns: new[] { "ApplicationId", "ReleaseId" });

            migrationBuilder.CreateIndex(
                name: "IX_applications_deployments_Running",
                table: "applications_deployments",
                columns: new[] { "TenantId", "ApplicationId" },
                unique: true,
                filter: "\"State\" = 'Running'");

            migrationBuilder.CreateIndex(
                name: "IX_applications_deployments_TenantId",
                table: "applications_deployments",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_applications_deployments_TenantId_ApplicationId_CreatedAt",
                table: "applications_deployments",
                columns: new[] { "TenantId", "ApplicationId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_applications_deployments_Waiting",
                table: "applications_deployments",
                columns: new[] { "TenantId", "ApplicationId" },
                unique: true,
                filter: "\"State\" = 'Waiting'");

            migrationBuilder.CreateIndex(
                name: "IX_applications_releases_ApplicationId_UploadId",
                table: "applications_releases",
                columns: new[] { "ApplicationId", "UploadId" });

            migrationBuilder.CreateIndex(
                name: "IX_applications_releases_TenantId",
                table: "applications_releases",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_applications_releases_TenantId_ApplicationId_Number",
                table: "applications_releases",
                columns: new[] { "TenantId", "ApplicationId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_applications_tasks_ApplicationId",
                table: "applications_tasks",
                column: "ApplicationId");

            migrationBuilder.CreateIndex(
                name: "IX_applications_tasks_RequiresTaskId",
                table: "applications_tasks",
                column: "RequiresTaskId");

            migrationBuilder.CreateIndex(
                name: "IX_applications_tasks_Running",
                table: "applications_tasks",
                columns: new[] { "TenantId", "ApplicationId" },
                unique: true,
                filter: "\"State\" = 'Running'");

            migrationBuilder.CreateIndex(
                name: "IX_applications_tasks_Server_State_CreatedAt",
                table: "applications_tasks",
                columns: new[] { "Server", "State", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_applications_tasks_TenantId",
                table: "applications_tasks",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_applications_tasks_TenantId_ApplicationId_CreatedAt",
                table: "applications_tasks",
                columns: new[] { "TenantId", "ApplicationId", "CreatedAt" });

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

            migrationBuilder.AddForeignKey(
                name: "FK_applications_applications_applications_releases_Id_CurrentR~",
                table: "applications_applications",
                columns: new[] { "Id", "CurrentReleaseId" },
                principalTable: "applications_releases",
                principalColumns: new[] { "ApplicationId", "Id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_applications_applications_applications_releases_Id_CurrentR~",
                table: "applications_applications");

            migrationBuilder.DropTable(
                name: "applications_deployments");

            migrationBuilder.DropTable(
                name: "applications_tasks");

            migrationBuilder.DropTable(
                name: "eolent_job_active");

            migrationBuilder.DropTable(
                name: "eolent_job_holidays");

            migrationBuilder.DropTable(
                name: "eolent_job_runs");

            migrationBuilder.DropTable(
                name: "eolent_job_schedules");

            migrationBuilder.DropTable(
                name: "applications_releases");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_applications_uploads_ApplicationId_Id",
                table: "applications_uploads");

            migrationBuilder.DropIndex(
                name: "IX_applications_applications_Id_CurrentReleaseId",
                table: "applications_applications");

            migrationBuilder.DropColumn(
                name: "CurrentReleaseId",
                table: "applications_applications");

            migrationBuilder.CreateIndex(
                name: "IX_applications_uploads_ApplicationId",
                table: "applications_uploads",
                column: "ApplicationId");
        }
    }
}
