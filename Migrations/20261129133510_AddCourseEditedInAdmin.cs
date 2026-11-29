using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LoopCastsWeb.Migrations
{
    /// <inheritdoc />
    public partial class AddCourseEditedInAdmin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "EditedInAdmin",
                table: "Courses",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            // Courses that already have lessons were managed in the admin (#63): keep them out of the CSV import too
            migrationBuilder.Sql("UPDATE Courses SET EditedInAdmin = 1 WHERE Id IN (SELECT CourseId FROM Videos);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "EditedInAdmin",
                table: "Courses");
        }
    }
}
