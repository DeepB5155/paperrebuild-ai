using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PaperRebuild.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProjectContentTypesAndDimensions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "content_types",
                table: "projects",
                type: "jsonb",
                nullable: false,
                defaultValueSql: "'[]'::jsonb");

            migrationBuilder.AddColumn<int>(
                name: "default_page_height",
                table: "projects",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "default_page_width",
                table: "projects",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "content_types",
                table: "projects");

            migrationBuilder.DropColumn(
                name: "default_page_height",
                table: "projects");

            migrationBuilder.DropColumn(
                name: "default_page_width",
                table: "projects");
        }
    }
}
