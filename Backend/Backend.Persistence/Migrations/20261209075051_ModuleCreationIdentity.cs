using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ModuleCreationIdentity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "creation_fingerprint",
                table: "modules",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "creation_operation_id",
                table: "modules",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_modules_course_id_creation_operation_id",
                table: "modules",
                columns: new[] { "course_id", "creation_operation_id" },
                unique: true,
                filter: "creation_operation_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_modules_course_id_creation_operation_id",
                table: "modules");

            migrationBuilder.DropColumn(
                name: "creation_fingerprint",
                table: "modules");

            migrationBuilder.DropColumn(
                name: "creation_operation_id",
                table: "modules");
        }
    }
}
