using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PaperRebuild.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddUploadPreprocessingResults : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "upload_preprocessing_results",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    upload_id = table.Column<Guid>(type: "uuid", nullable: false),
                    algorithm_version = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    config_hash = table.Column<string>(type: "char(64)", nullable: false),
                    config_json = table.Column<string>(type: "jsonb", nullable: false),
                    source_sha256_hash = table.Column<string>(type: "char(64)", nullable: false),
                    working_storage_key = table.Column<string>(type: "text", nullable: false),
                    preview_storage_key = table.Column<string>(type: "text", nullable: false),
                    thumbnail_storage_key = table.Column<string>(type: "text", nullable: false),
                    working_sha256_hash = table.Column<string>(type: "char(64)", nullable: false),
                    quality_score = table.Column<double>(type: "double precision", nullable: false),
                    quality_status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    warning_count = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    metrics_json = table.Column<string>(type: "jsonb", nullable: false),
                    warnings_json = table.Column<string>(type: "jsonb", nullable: false),
                    retake_suggestions_json = table.Column<string>(type: "jsonb", nullable: false),
                    coordinate_transform_json = table.Column<string>(type: "jsonb", nullable: false),
                    processing_ms = table.Column<double>(type: "double precision", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "NOW()"),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "NOW()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_upload_preprocessing_results", x => x.id);
                    table.ForeignKey(
                        name: "FK_upload_preprocessing_results_uploads_upload_id",
                        column: x => x.upload_id,
                        principalTable: "uploads",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_upload_preprocessing_quality_status",
                table: "upload_preprocessing_results",
                column: "quality_status");

            migrationBuilder.CreateIndex(
                name: "ux_upload_preprocessing_upload_id",
                table: "upload_preprocessing_results",
                column: "upload_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "upload_preprocessing_results");
        }
    }
}
