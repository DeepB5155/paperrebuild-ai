using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PaperRebuild.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddFragmentSegmentationMetadata : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_fragments_page_id",
                table: "fragments");

            migrationBuilder.DropIndex(
                name: "ux_fragments_page_code",
                table: "fragments");

            migrationBuilder.AddColumn<string>(
                name: "segmentation_overlay_storage_key",
                table: "uploads",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "algorithm_version",
                table: "fragments",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "deleted_at",
                table: "fragments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_deleted",
                table: "fragments",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "is_overlapping_suspect",
                table: "fragments",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "is_touching_split",
                table: "fragments",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "lineage_json",
                table: "fragments",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "source_height",
                table: "fragments",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "source_width",
                table: "fragments",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "source_x",
                table: "fragments",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "source_y",
                table: "fragments",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "transform_json",
                table: "fragments",
                type: "jsonb",
                nullable: false,
                defaultValue: "{}");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "updated_at",
                table: "fragments",
                type: "timestamp with time zone",
                nullable: false,
                defaultValueSql: "NOW()");

            migrationBuilder.CreateIndex(
                name: "ix_fragments_page_active",
                table: "fragments",
                columns: new[] { "page_id", "is_deleted" });

            migrationBuilder.CreateIndex(
                name: "ux_fragments_page_code",
                table: "fragments",
                columns: new[] { "page_id", "fragment_code" },
                unique: true,
                filter: "is_deleted = false");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_fragments_page_active",
                table: "fragments");

            migrationBuilder.DropIndex(
                name: "ux_fragments_page_code",
                table: "fragments");

            migrationBuilder.DropColumn(
                name: "segmentation_overlay_storage_key",
                table: "uploads");

            migrationBuilder.DropColumn(
                name: "algorithm_version",
                table: "fragments");

            migrationBuilder.DropColumn(
                name: "deleted_at",
                table: "fragments");

            migrationBuilder.DropColumn(
                name: "is_deleted",
                table: "fragments");

            migrationBuilder.DropColumn(
                name: "is_overlapping_suspect",
                table: "fragments");

            migrationBuilder.DropColumn(
                name: "is_touching_split",
                table: "fragments");

            migrationBuilder.DropColumn(
                name: "lineage_json",
                table: "fragments");

            migrationBuilder.DropColumn(
                name: "source_height",
                table: "fragments");

            migrationBuilder.DropColumn(
                name: "source_width",
                table: "fragments");

            migrationBuilder.DropColumn(
                name: "source_x",
                table: "fragments");

            migrationBuilder.DropColumn(
                name: "source_y",
                table: "fragments");

            migrationBuilder.DropColumn(
                name: "transform_json",
                table: "fragments");

            migrationBuilder.DropColumn(
                name: "updated_at",
                table: "fragments");

            migrationBuilder.CreateIndex(
                name: "ix_fragments_page_id",
                table: "fragments",
                column: "page_id");

            migrationBuilder.CreateIndex(
                name: "ux_fragments_page_code",
                table: "fragments",
                columns: new[] { "page_id", "fragment_code" },
                unique: true);
        }
    }
}
