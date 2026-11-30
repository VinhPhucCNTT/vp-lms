using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AssessmentAttemptDeadline : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "expires_at",
                table: "assessment_attempts",
                type: "timestamp with time zone",
                nullable: true);

            // Existing timed attempts retain their start time and use the duration known at migration.
            migrationBuilder.Sql("""
                UPDATE assessment_attempts AS attempt
                SET expires_at = attempt.started_at + assessment.time_limit_minutes * interval '1 minute'
                FROM assessments AS assessment
                WHERE attempt.assessment_id = assessment.id
                  AND assessment.time_limit_minutes > 0
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "expires_at",
                table: "assessment_attempts");
        }
    }
}
