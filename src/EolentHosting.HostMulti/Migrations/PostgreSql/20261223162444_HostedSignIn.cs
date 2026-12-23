using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EolentHosting.HostMulti.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class HostedSignIn : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_applications_applications_SignInMode",
                table: "applications_applications");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "SignInClientDeletedAt",
                table: "applications_applications",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SignInClientId",
                table: "applications_applications",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SignInProjectId",
                table: "applications_applications",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_applications_applications_SignInMode",
                table: "applications_applications",
                sql: "\"SignInMode\" IN ('Oidc', 'Own', 'Hosted')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_applications_applications_SignInMode",
                table: "applications_applications");

            migrationBuilder.DropColumn(
                name: "SignInClientDeletedAt",
                table: "applications_applications");

            migrationBuilder.DropColumn(
                name: "SignInClientId",
                table: "applications_applications");

            migrationBuilder.DropColumn(
                name: "SignInProjectId",
                table: "applications_applications");

            migrationBuilder.AddCheckConstraint(
                name: "CK_applications_applications_SignInMode",
                table: "applications_applications",
                sql: "\"SignInMode\" IN ('Oidc', 'Own')");
        }
    }
}
