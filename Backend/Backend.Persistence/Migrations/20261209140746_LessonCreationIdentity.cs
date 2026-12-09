using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class LessonCreationIdentity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "creation_fingerprint",
                table: "course_activities",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "creation_operation_id",
                table: "course_activities",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_course_activities_module_id_creation_operation_id",
                table: "course_activities",
                columns: new[] { "module_id", "creation_operation_id" },
                unique: true,
                filter: "creation_operation_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_course_activities_module_id_order_index",
                table: "course_activities",
                columns: new[] { "module_id", "order_index" },
                unique: true,
                filter: "is_deleted = false");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_course_activities_module_id_creation_operation_id",
                table: "course_activities");

            migrationBuilder.DropIndex(
                name: "ix_course_activities_module_id_order_index",
                table: "course_activities");

            migrationBuilder.DropColumn(
                name: "creation_fingerprint",
                table: "course_activities");

            migrationBuilder.DropColumn(
                name: "creation_operation_id",
                table: "course_activities");
        }
    }
}
