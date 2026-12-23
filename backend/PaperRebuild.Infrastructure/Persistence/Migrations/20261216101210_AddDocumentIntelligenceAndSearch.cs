using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PaperRebuild.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDocumentIntelligenceAndSearch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "document_page_intelligences",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    page_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version_id = table.Column<Guid>(type: "uuid", nullable: true),
                    algorithm_version = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    category = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    category_confidence = table.Column<double>(type: "double precision", nullable: false),
                    is_category_advisory = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    category_keywords_json = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'[]'::jsonb"),
                    category_explanation = table.Column<string>(type: "text", nullable: false, defaultValue: ""),
                    tables_json = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'[]'::jsonb"),
                    full_page_text = table.Column<string>(type: "text", nullable: false, defaultValue: ""),
                    original_pixels_note = table.Column<string>(type: "text", nullable: false, defaultValue: ""),
                    processing_ms = table.Column<double>(type: "double precision", nullable: false, defaultValue: 0.0),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "NOW()"),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "NOW()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_document_page_intelligences", x => x.id);
                    table.ForeignKey(
                        name: "FK_document_page_intelligences_document_pages_page_id",
                        column: x => x.page_id,
                        principalTable: "document_pages",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_document_page_intelligences_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_document_page_intelligences_reconstruction_versions_version~",
                        column: x => x.version_id,
                        principalTable: "reconstruction_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "document_text_regions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    intelligence_id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    page_id = table.Column<Guid>(type: "uuid", nullable: false),
                    page_number = table.Column<int>(type: "integer", nullable: false),
                    fragment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    fragment_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    external_region_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    ocr_text = table.Column<string>(type: "text", nullable: false, defaultValue: ""),
                    display_text = table.Column<string>(type: "text", nullable: false, defaultValue: ""),
                    confidence = table.Column<double>(type: "double precision", nullable: false),
                    page_x = table.Column<double>(type: "double precision", nullable: false),
                    page_y = table.Column<double>(type: "double precision", nullable: false),
                    page_width = table.Column<double>(type: "double precision", nullable: false),
                    page_height = table.Column<double>(type: "double precision", nullable: false),
                    is_user_corrected = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    correction_note = table.Column<string>(type: "text", nullable: true),
                    corrected_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    corrected_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    source_layer = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false, defaultValue: "ocr_transcription_derived"),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "NOW()"),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "NOW()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_document_text_regions", x => x.id);
                    table.ForeignKey(
                        name: "FK_document_text_regions_document_page_intelligences_intellige~",
                        column: x => x.intelligence_id,
                        principalTable: "document_page_intelligences",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_document_text_regions_document_pages_page_id",
                        column: x => x.page_id,
                        principalTable: "document_pages",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_document_text_regions_fragments_fragment_id",
                        column: x => x.fragment_id,
                        principalTable: "fragments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_document_text_regions_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_document_text_regions_users_corrected_by_user_id",
                        column: x => x.corrected_by_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "ix_document_page_intelligences_project_id",
                table: "document_page_intelligences",
                column: "project_id");

            migrationBuilder.CreateIndex(
                name: "IX_document_page_intelligences_version_id",
                table: "document_page_intelligences",
                column: "version_id");

            migrationBuilder.CreateIndex(
                name: "ux_document_page_intelligences_page_id",
                table: "document_page_intelligences",
                column: "page_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_document_text_regions_corrected_by_user_id",
                table: "document_text_regions",
                column: "corrected_by_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_document_text_regions_fragment_id",
                table: "document_text_regions",
                column: "fragment_id");

            migrationBuilder.CreateIndex(
                name: "IX_document_text_regions_page_id",
                table: "document_text_regions",
                column: "page_id");

            migrationBuilder.CreateIndex(
                name: "ix_document_text_regions_project_page",
                table: "document_text_regions",
                columns: new[] { "project_id", "page_number" });

            migrationBuilder.CreateIndex(
                name: "ux_document_text_regions_intel_external_id",
                table: "document_text_regions",
                columns: new[] { "intelligence_id", "external_region_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "document_text_regions");

            migrationBuilder.DropTable(
                name: "document_page_intelligences");
        }
    }
}
