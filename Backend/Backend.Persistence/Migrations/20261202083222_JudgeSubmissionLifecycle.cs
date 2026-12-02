using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class JudgeSubmissionLifecycle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<bool>(
                name: "is_accepted",
                table: "problem_test_results",
                type: "boolean",
                nullable: true,
                oldClrType: typeof(bool),
                oldType: "boolean");

            migrationBuilder.AddColumn<int>(
                name: "captured_order",
                table: "problem_test_results",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "captured_visible",
                table: "problem_test_results",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "dispatch_token",
                table: "problem_submissions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "work_expires_at",
                table: "problem_submissions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_problem_test_results_submission_id_captured_order",
                table: "problem_test_results",
                columns: new[] { "submission_id", "captured_order" },
                unique: true,
                filter: "is_deleted = false AND captured_order IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_problem_test_results_submission_id_test_case_id",
                table: "problem_test_results",
                columns: new[] { "submission_id", "test_case_id" },
                unique: true,
                filter: "is_deleted = false AND captured_order IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_problem_test_results_capture",
                table: "problem_test_results",
                sql: "(captured_order IS NULL AND captured_visible IS NULL AND is_accepted IS NOT NULL) OR (captured_order IS NOT NULL AND captured_visible IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "ix_problem_submissions_dispatch_token",
                table: "problem_submissions",
                column: "dispatch_token",
                unique: true,
                filter: "dispatch_token IS NOT NULL");

            // Old active rows have no trusted dispatch identity. Preserve the submissions and their results.
            migrationBuilder.Sql("""
                UPDATE problem_submissions
                SET status = 'SystemError', updated_at = clock_timestamp()
                WHERE is_deleted = false AND status IN ('Queued', 'Running')
                """);

            migrationBuilder.AddCheckConstraint(
                name: "ck_problem_submissions_live_active_lease",
                table: "problem_submissions",
                sql: "is_deleted OR status NOT IN ('Queued', 'Running') OR (dispatch_token IS NOT NULL AND dispatch_token <> '00000000-0000-0000-0000-000000000000' AND work_expires_at IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "ux_problem_submissions_one_live_active_per_user",
                table: "problem_submissions",
                column: "user_id",
                unique: true,
                filter: "is_deleted = false AND status IN ('Queued', 'Running')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The old schema cannot represent captured membership or unevaluated outcomes.
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM problem_submissions WHERE dispatch_token IS NOT NULL)
                       OR EXISTS (SELECT 1 FROM problem_test_results WHERE captured_order IS NOT NULL) THEN
                        RAISE EXCEPTION 'Cannot downgrade with lifecycle submissions or captured judge results';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropIndex(
                name: "ix_problem_test_results_submission_id_captured_order",
                table: "problem_test_results");

            migrationBuilder.DropIndex(
                name: "ix_problem_test_results_submission_id_test_case_id",
                table: "problem_test_results");

            migrationBuilder.DropCheckConstraint(
                name: "ck_problem_test_results_capture",
                table: "problem_test_results");

            migrationBuilder.DropIndex(
                name: "ix_problem_submissions_dispatch_token",
                table: "problem_submissions");

            migrationBuilder.DropIndex(
                name: "ux_problem_submissions_one_live_active_per_user",
                table: "problem_submissions");

            migrationBuilder.DropCheckConstraint(
                name: "ck_problem_submissions_live_active_lease",
                table: "problem_submissions");

            migrationBuilder.DropColumn(
                name: "captured_order",
                table: "problem_test_results");

            migrationBuilder.DropColumn(
                name: "captured_visible",
                table: "problem_test_results");

            migrationBuilder.DropColumn(
                name: "dispatch_token",
                table: "problem_submissions");

            migrationBuilder.DropColumn(
                name: "work_expires_at",
                table: "problem_submissions");

            migrationBuilder.AlterColumn<bool>(
                name: "is_accepted",
                table: "problem_test_results",
                type: "boolean",
                nullable: false,
                defaultValue: false,
                oldClrType: typeof(bool),
                oldType: "boolean",
                oldNullable: true);
        }
    }
}
