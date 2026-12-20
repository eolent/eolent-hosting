using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EolentHosting.Login.Migrations
{
    /// <inheritdoc />
    public partial class SignUpHold : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Hold",
                table: "signup_records",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "None");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "HoldAt",
                table: "signup_records",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "HoldReason",
                table: "signup_records",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Hold",
                table: "signup_records");

            migrationBuilder.DropColumn(
                name: "HoldAt",
                table: "signup_records");

            migrationBuilder.DropColumn(
                name: "HoldReason",
                table: "signup_records");
        }
    }
}
