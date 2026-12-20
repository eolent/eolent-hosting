using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EolentHosting.Login.Migrations
{
    /// <inheritdoc />
    public partial class SignUpFacts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "compliance_records",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UserId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Json = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_compliance_records", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "signup_records",
                columns: table => new
                {
                    UserId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    Name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Organisation = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    Country = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    Region = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    SignUpIp = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    IpCountry = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_signup_records", x => x.UserId);
                });

            migrationBuilder.CreateIndex(
                name: "IX_compliance_records_UserId_At",
                table: "compliance_records",
                columns: new[] { "UserId", "At" });

            // The records are append-only: the database refuses to change or delete an entry, whoever asks.
            migrationBuilder.Sql(@"
CREATE FUNCTION compliance_records_append_only() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'compliance_records is append-only';
END;
$$;
CREATE TRIGGER compliance_records_append_only BEFORE UPDATE OR DELETE ON compliance_records
    FOR EACH ROW EXECUTE FUNCTION compliance_records_append_only();
CREATE TRIGGER compliance_records_no_truncate BEFORE TRUNCATE ON compliance_records
    FOR EACH STATEMENT EXECUTE FUNCTION compliance_records_append_only();");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER compliance_records_no_truncate ON compliance_records; DROP TRIGGER compliance_records_append_only ON compliance_records; DROP FUNCTION compliance_records_append_only();");

            migrationBuilder.DropTable(
                name: "compliance_records");

            migrationBuilder.DropTable(
                name: "signup_records");
        }
    }
}
