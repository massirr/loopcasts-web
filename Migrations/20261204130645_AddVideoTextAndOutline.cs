using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LoopCastsWeb.Migrations
{
    /// <inheritdoc />
    public partial class AddVideoTextAndOutline : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "FromOutline",
                table: "Videos",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Text",
                table: "Videos",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            // #138: lessons that approved outlines added before this column existed: same course, position and title as
            // the approved payload (JSON). A lesson added by hand never matches, so the agent leaves it alone.
            migrationBuilder.Sql("""
                UPDATE Videos SET FromOutline = 1
                WHERE Status = 'BeingGenerated' AND EXISTS (
                    SELECT 1 FROM Proposals p, json_each(p.Payload) j
                    WHERE p.Type = 'course.lessons' AND p.Status = 'Approved' AND p.Target = CAST(Videos.CourseId AS TEXT)
                      AND j.key + 1 = Videos.Position AND trim(json_extract(j.value, '$.Title')) = Videos.Title);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FromOutline",
                table: "Videos");

            migrationBuilder.DropColumn(
                name: "Text",
                table: "Videos");
        }
    }
}
