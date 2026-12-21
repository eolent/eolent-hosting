using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EolentHosting.HostMulti.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class AddEgress : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Egress",
                table: "applications_applications",
                type: "character varying(10)",
                maxLength: 10,
                nullable: false,
                defaultValue: "open");

            migrationBuilder.AddCheckConstraint(
                name: "CK_applications_applications_Egress",
                table: "applications_applications",
                sql: "\"Egress\" IN ('open', 'closed')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_applications_applications_Egress",
                table: "applications_applications");

            migrationBuilder.DropColumn(
                name: "Egress",
                table: "applications_applications");
        }
    }
}
