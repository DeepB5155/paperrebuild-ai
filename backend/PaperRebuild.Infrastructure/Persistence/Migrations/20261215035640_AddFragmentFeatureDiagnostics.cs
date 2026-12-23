using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PaperRebuild.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddFragmentFeatureDiagnostics : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "debug_overlay_storage_key",
                table: "fragment_features",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "feature_hash",
                table: "fragment_features",
                type: "char(64)",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "processing_ms",
                table: "fragment_features",
                type: "double precision",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<string>(
                name: "quality_indicators",
                table: "fragment_features",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "updated_at",
                table: "fragment_features",
                type: "timestamp with time zone",
                nullable: false,
                defaultValueSql: "NOW()");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "debug_overlay_storage_key",
                table: "fragment_features");

            migrationBuilder.DropColumn(
                name: "feature_hash",
                table: "fragment_features");

            migrationBuilder.DropColumn(
                name: "processing_ms",
                table: "fragment_features");

            migrationBuilder.DropColumn(
                name: "quality_indicators",
                table: "fragment_features");

            migrationBuilder.DropColumn(
                name: "updated_at",
                table: "fragment_features");
        }
    }
}
