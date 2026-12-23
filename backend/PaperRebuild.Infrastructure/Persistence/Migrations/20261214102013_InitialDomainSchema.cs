using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PaperRebuild.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialDomainSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:PostgresExtension:pgcrypto", ",,");

            migrationBuilder.CreateTable(
                name: "users",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    password_hash = table.Column<string>(type: "text", nullable: false),
                    display_name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "NOW()"),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "NOW()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_users", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "projects",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    description = table.Column<string>(type: "text", nullable: true),
                    input_mode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    output_mode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    page_mode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    cut_type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    default_page_size = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: "draft"),
                    is_archived = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "NOW()"),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "NOW()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_projects", x => x.id);
                    table.ForeignKey(
                        name: "FK_projects_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "refresh_tokens",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    token_hash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    replaced_by_token_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_by_ip = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "NOW()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_refresh_tokens", x => x.id);
                    table.ForeignKey(
                        name: "FK_refresh_tokens_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "audit_events",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    project_id = table.Column<Guid>(type: "uuid", nullable: true),
                    action = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    entity_type = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    entity_id = table.Column<Guid>(type: "uuid", nullable: true),
                    metadata_json = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb"),
                    correlation_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "NOW()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_audit_events", x => x.id);
                    table.ForeignKey(
                        name: "FK_audit_events_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_audit_events_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "document_pages",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    page_number = table.Column<int>(type: "integer", nullable: false),
                    page_size = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    width = table.Column<int>(type: "integer", nullable: true),
                    height = table.Column<int>(type: "integer", nullable: true),
                    status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: "draft"),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "NOW()"),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "NOW()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_document_pages", x => x.id);
                    table.CheckConstraint("ck_document_pages_dimensions_positive", "(width IS NULL OR width > 0) AND (height IS NULL OR height > 0)");
                    table.CheckConstraint("ck_document_pages_page_number_positive", "page_number >= 1");
                    table.ForeignKey(
                        name: "FK_document_pages_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "reconstruction_jobs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    page_id = table.Column<Guid>(type: "uuid", nullable: false),
                    job_type = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false, defaultValue: "reconstruction"),
                    status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: "queued"),
                    progress_percent = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)0),
                    current_stage = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    config_json = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb"),
                    algorithm_version = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    idempotency_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    retry_count = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    correlation_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    error_code = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    error_message = table.Column<string>(type: "text", nullable: true),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "NOW()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_reconstruction_jobs", x => x.id);
                    table.CheckConstraint("ck_reconstruction_jobs_progress_range", "progress_percent >= 0 AND progress_percent <= 100");
                    table.ForeignKey(
                        name: "FK_reconstruction_jobs_document_pages_page_id",
                        column: x => x.page_id,
                        principalTable: "document_pages",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "uploads",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    page_id = table.Column<Guid>(type: "uuid", nullable: true),
                    storage_key = table.Column<string>(type: "text", nullable: false),
                    original_filename = table.Column<string>(type: "text", nullable: false),
                    content_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    file_size = table.Column<long>(type: "bigint", nullable: false),
                    sha256_hash = table.Column<string>(type: "char(64)", nullable: false),
                    upload_type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    width = table.Column<int>(type: "integer", nullable: true),
                    height = table.Column<int>(type: "integer", nullable: true),
                    idempotency_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "NOW()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_uploads", x => x.id);
                    table.CheckConstraint("ck_uploads_file_size_positive", "file_size > 0");
                    table.ForeignKey(
                        name: "FK_uploads_document_pages_page_id",
                        column: x => x.page_id,
                        principalTable: "document_pages",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_uploads_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "reconstruction_versions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version_number = table.Column<int>(type: "integer", nullable: false),
                    original_output_storage_key = table.Column<string>(type: "text", nullable: true),
                    enhanced_output_storage_key = table.Column<string>(type: "text", nullable: true),
                    metadata_json = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb"),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "NOW()"),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_reconstruction_versions", x => x.id);
                    table.CheckConstraint("ck_reconstruction_versions_number_positive", "version_number >= 1");
                    table.ForeignKey(
                        name: "FK_reconstruction_versions_reconstruction_jobs_job_id",
                        column: x => x.job_id,
                        principalTable: "reconstruction_jobs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_reconstruction_versions_users_created_by",
                        column: x => x.created_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "fragments",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    page_id = table.Column<Guid>(type: "uuid", nullable: false),
                    upload_id = table.Column<Guid>(type: "uuid", nullable: false),
                    fragment_code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    image_storage_key = table.Column<string>(type: "text", nullable: false),
                    mask_storage_key = table.Column<string>(type: "text", nullable: true),
                    boundary_json = table.Column<string>(type: "jsonb", nullable: true),
                    edge_type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "unknown"),
                    width = table.Column<int>(type: "integer", nullable: true),
                    height = table.Column<int>(type: "integer", nullable: true),
                    rotation_hint = table.Column<double>(type: "double precision", nullable: true),
                    quality_score = table.Column<double>(type: "double precision", nullable: true),
                    detection_status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: "detected"),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "NOW()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_fragments", x => x.id);
                    table.ForeignKey(
                        name: "FK_fragments_document_pages_page_id",
                        column: x => x.page_id,
                        principalTable: "document_pages",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_fragments_uploads_upload_id",
                        column: x => x.upload_id,
                        principalTable: "uploads",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "exported_files",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    format = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    output_type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    storage_key = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "NOW()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_exported_files", x => x.id);
                    table.ForeignKey(
                        name: "FK_exported_files_projects_project_id",
                        column: x => x.project_id,
                        principalTable: "projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_exported_files_reconstruction_versions_version_id",
                        column: x => x.version_id,
                        principalTable: "reconstruction_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "candidate_matches",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    fragment_a_id = table.Column<Guid>(type: "uuid", nullable: false),
                    fragment_b_id = table.Column<Guid>(type: "uuid", nullable: false),
                    score = table.Column<double>(type: "double precision", nullable: false),
                    score_breakdown = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb"),
                    transformation_json = table.Column<string>(type: "jsonb", nullable: true),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "proposed"),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "NOW()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_candidate_matches", x => x.id);
                    table.CheckConstraint("ck_candidate_matches_distinct_fragments", "fragment_a_id <> fragment_b_id");
                    table.ForeignKey(
                        name: "FK_candidate_matches_fragments_fragment_a_id",
                        column: x => x.fragment_a_id,
                        principalTable: "fragments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_candidate_matches_fragments_fragment_b_id",
                        column: x => x.fragment_b_id,
                        principalTable: "fragments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_candidate_matches_reconstruction_jobs_job_id",
                        column: x => x.job_id,
                        principalTable: "reconstruction_jobs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "fragment_features",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    fragment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ocr_text = table.Column<string>(type: "text", nullable: true),
                    ocr_data = table.Column<string>(type: "jsonb", nullable: true),
                    edge_features = table.Column<string>(type: "jsonb", nullable: true),
                    geometry_features = table.Column<string>(type: "jsonb", nullable: true),
                    visual_features = table.Column<string>(type: "jsonb", nullable: true),
                    feature_version = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "NOW()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_fragment_features", x => x.id);
                    table.ForeignKey(
                        name: "FK_fragment_features_fragments_fragment_id",
                        column: x => x.fragment_id,
                        principalTable: "fragments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "fragment_placements",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "gen_random_uuid()"),
                    version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    fragment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    x = table.Column<double>(type: "double precision", nullable: false),
                    y = table.Column<double>(type: "double precision", nullable: false),
                    rotation = table.Column<double>(type: "double precision", nullable: false, defaultValue: 0.0),
                    scale = table.Column<double>(type: "double precision", nullable: false, defaultValue: 1.0),
                    confidence = table.Column<double>(type: "double precision", nullable: true),
                    is_locked = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    is_verified = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    placement_source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "automatic"),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "NOW()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_fragment_placements", x => x.id);
                    table.ForeignKey(
                        name: "FK_fragment_placements_fragments_fragment_id",
                        column: x => x.fragment_id,
                        principalTable: "fragments",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_fragment_placements_reconstruction_versions_version_id",
                        column: x => x.version_id,
                        principalTable: "reconstruction_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_audit_events_project_created",
                table: "audit_events",
                columns: new[] { "project_id", "created_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_audit_events_user_created",
                table: "audit_events",
                columns: new[] { "user_id", "created_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "IX_candidate_matches_fragment_a_id",
                table: "candidate_matches",
                column: "fragment_a_id");

            migrationBuilder.CreateIndex(
                name: "IX_candidate_matches_fragment_b_id",
                table: "candidate_matches",
                column: "fragment_b_id");

            migrationBuilder.CreateIndex(
                name: "ix_matches_job_score",
                table: "candidate_matches",
                columns: new[] { "job_id", "score" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_pages_project_id",
                table: "document_pages",
                column: "project_id");

            migrationBuilder.CreateIndex(
                name: "ux_document_pages_project_page_number",
                table: "document_pages",
                columns: new[] { "project_id", "page_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_exported_files_project_version",
                table: "exported_files",
                columns: new[] { "project_id", "version_id" });

            migrationBuilder.CreateIndex(
                name: "IX_exported_files_version_id",
                table: "exported_files",
                column: "version_id");

            migrationBuilder.CreateIndex(
                name: "ix_features_fragment_id",
                table: "fragment_features",
                column: "fragment_id");

            migrationBuilder.CreateIndex(
                name: "ux_fragment_features_fragment_version",
                table: "fragment_features",
                columns: new[] { "fragment_id", "feature_version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_fragment_placements_fragment_id",
                table: "fragment_placements",
                column: "fragment_id");

            migrationBuilder.CreateIndex(
                name: "ix_placements_version",
                table: "fragment_placements",
                column: "version_id");

            migrationBuilder.CreateIndex(
                name: "ux_placements_version_fragment",
                table: "fragment_placements",
                columns: new[] { "version_id", "fragment_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_fragments_page_id",
                table: "fragments",
                column: "page_id");

            migrationBuilder.CreateIndex(
                name: "ix_fragments_upload_id",
                table: "fragments",
                column: "upload_id");

            migrationBuilder.CreateIndex(
                name: "ux_fragments_page_code",
                table: "fragments",
                columns: new[] { "page_id", "fragment_code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_projects_user_id",
                table: "projects",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_projects_user_status",
                table: "projects",
                columns: new[] { "user_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_jobs_page_status",
                table: "reconstruction_jobs",
                columns: new[] { "page_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ux_jobs_page_idempotency",
                table: "reconstruction_jobs",
                columns: new[] { "page_id", "idempotency_key" },
                unique: true,
                filter: "idempotency_key IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_reconstruction_versions_created_by",
                table: "reconstruction_versions",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "ux_versions_job_number",
                table: "reconstruction_versions",
                columns: new[] { "job_id", "version_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_refresh_tokens_user_id",
                table: "refresh_tokens",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ux_refresh_tokens_token_hash",
                table: "refresh_tokens",
                column: "token_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_uploads_page_id",
                table: "uploads",
                column: "page_id");

            migrationBuilder.CreateIndex(
                name: "ix_uploads_project_hash",
                table: "uploads",
                columns: new[] { "project_id", "sha256_hash" });

            migrationBuilder.CreateIndex(
                name: "ux_uploads_project_idempotency",
                table: "uploads",
                columns: new[] { "project_id", "idempotency_key" },
                unique: true,
                filter: "idempotency_key IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_users_email",
                table: "users",
                column: "email",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "audit_events");

            migrationBuilder.DropTable(
                name: "candidate_matches");

            migrationBuilder.DropTable(
                name: "exported_files");

            migrationBuilder.DropTable(
                name: "fragment_features");

            migrationBuilder.DropTable(
                name: "fragment_placements");

            migrationBuilder.DropTable(
                name: "refresh_tokens");

            migrationBuilder.DropTable(
                name: "fragments");

            migrationBuilder.DropTable(
                name: "reconstruction_versions");

            migrationBuilder.DropTable(
                name: "uploads");

            migrationBuilder.DropTable(
                name: "reconstruction_jobs");

            migrationBuilder.DropTable(
                name: "document_pages");

            migrationBuilder.DropTable(
                name: "projects");

            migrationBuilder.DropTable(
                name: "users");
        }
    }
}
