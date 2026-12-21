using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EolentHosting.HostMulti.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class AddDatabaseLimit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "DatabaseMegabytes",
                table: "applications_applications",
                type: "integer",
                nullable: false,
                defaultValue: 5120);

            migrationBuilder.AddCheckConstraint(
                name: "CK_applications_applications_DatabaseMegabytes",
                table: "applications_applications",
                sql: "\"DatabaseMegabytes\" BETWEEN 100 AND 1048576");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_applications_applications_DatabaseMegabytes",
                table: "applications_applications");

            migrationBuilder.DropColumn(
                name: "DatabaseMegabytes",
                table: "applications_applications");
        }
    }
}
