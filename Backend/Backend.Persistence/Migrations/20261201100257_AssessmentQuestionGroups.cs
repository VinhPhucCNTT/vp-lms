using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Backend.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AssessmentQuestionGroups : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "group_id",
                table: "assessment_questions",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "assessment_question_groups",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    assessment_id = table.Column<long>(type: "bigint", nullable: false),
                    order_index = table.Column<int>(type: "integer", nullable: false),
                    draw_count = table.Column<int>(type: "integer", nullable: false),
                    points_per_question = table.Column<decimal>(type: "numeric", nullable: false),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    deleted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_assessment_question_groups", x => x.id);
                    table.UniqueConstraint("ak_assessment_question_groups_assessment_id_id", x => new { x.assessment_id, x.id });
                    table.CheckConstraint("ck_assessment_groups_draw_count", "draw_count > 0");
                    table.CheckConstraint("ck_assessment_groups_points", "points_per_question > 0 AND points_per_question <= 999.99 AND points_per_question = round(points_per_question, 2)");
                    table.ForeignKey(
                        name: "fk_assessment_question_groups_assessments_assessment_id",
                        column: x => x.assessment_id,
                        principalTable: "assessments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_assessment_questions_assessment_id_group_id",
                table: "assessment_questions",
                columns: new[] { "assessment_id", "group_id" });

            migrationBuilder.CreateIndex(
                name: "ix_assessment_question_groups_assessment_id_order_index",
                table: "assessment_question_groups",
                columns: new[] { "assessment_id", "order_index" },
                unique: true,
                filter: "is_deleted = false");

            migrationBuilder.AddForeignKey(
                name: "fk_assessment_questions_assessment_question_groups_assessment_",
                table: "assessment_questions",
                columns: new[] { "assessment_id", "group_id" },
                principalTable: "assessment_question_groups",
                principalColumns: new[] { "assessment_id", "id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_assessment_questions_assessment_question_groups_assessment_",
                table: "assessment_questions");

            migrationBuilder.DropTable(
                name: "assessment_question_groups");

            migrationBuilder.DropIndex(
                name: "ix_assessment_questions_assessment_id_group_id",
                table: "assessment_questions");

            migrationBuilder.DropColumn(
                name: "group_id",
                table: "assessment_questions");
        }
    }
}
