using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AssessmentPasswordHash : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "access_password_hash",
                table: "assessments",
                type: "text",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_assessments_one_access_credential",
                table: "assessments",
                sql: "access_password IS NULL OR access_password_hash IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Removing the hash column would silently open assessments protected by a converted credential.
            migrationBuilder.Sql("""
                LOCK TABLE assessments IN ACCESS EXCLUSIVE MODE;
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM assessments WHERE access_password_hash IS NOT NULL) THEN
                        RAISE EXCEPTION 'Cannot downgrade while assessments have password hashes.';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropCheckConstraint(
                name: "ck_assessments_one_access_credential",
                table: "assessments");

            migrationBuilder.DropColumn(
                name: "access_password_hash",
                table: "assessments");
        }
    }
}
