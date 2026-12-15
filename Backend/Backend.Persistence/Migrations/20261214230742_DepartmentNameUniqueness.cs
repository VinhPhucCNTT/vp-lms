using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DepartmentNameUniqueness : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:CollationDefinition:department_name_ci", "und-u-ks-level2,und-u-ks-level2,icu,False");

            migrationBuilder.AlterColumn<string>(
                name: "name",
                table: "departments",
                type: "text",
                nullable: false,
                collation: "department_name_ci",
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.CreateIndex(
                name: "ux_departments_name",
                table: "departments",
                column: "name",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_departments_name",
                table: "departments");

            migrationBuilder.AlterColumn<string>(
                name: "name",
                table: "departments",
                type: "text",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text",
                oldCollation: "department_name_ci");

            // Release the column dependency before dropping the PostgreSQL collation.
            migrationBuilder.AlterDatabase()
                .OldAnnotation("Npgsql:CollationDefinition:department_name_ci", "und-u-ks-level2,und-u-ks-level2,icu,False");
        }
    }
}
