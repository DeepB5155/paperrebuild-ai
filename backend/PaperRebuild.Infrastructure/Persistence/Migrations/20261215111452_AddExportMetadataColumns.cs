using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PaperRebuild.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddExportMetadataColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "content_type",
                table: "exported_files",
                type: "character varying(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "application/octet-stream");

            migrationBuilder.AddColumn<string>(
                name: "error_message",
                table: "exported_files",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "file_name",
                table: "exported_files",
                type: "character varying(255)",
                maxLength: 255,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<long>(
                name: "file_size_bytes",
                table: "exported_files",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<Guid>(
                name: "job_id",
                table: "exported_files",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "settings_json",
                table: "exported_files",
                type: "jsonb",
                nullable: false,
                defaultValueSql: "'{}'::jsonb");

            migrationBuilder.AddColumn<string>(
                name: "sha256_hash",
                table: "exported_files",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "status",
                table: "exported_files",
                type: "character varying(24)",
                maxLength: 24,
                nullable: false,
                defaultValue: "completed");

            migrationBuilder.CreateIndex(
                name: "IX_exported_files_job_id",
                table: "exported_files",
                column: "job_id");

            migrationBuilder.AddForeignKey(
                name: "FK_exported_files_reconstruction_jobs_job_id",
                table: "exported_files",
                column: "job_id",
                principalTable: "reconstruction_jobs",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_exported_files_reconstruction_jobs_job_id",
                table: "exported_files");

            migrationBuilder.DropIndex(
                name: "IX_exported_files_job_id",
                table: "exported_files");

            migrationBuilder.DropColumn(
                name: "content_type",
                table: "exported_files");

            migrationBuilder.DropColumn(
                name: "error_message",
                table: "exported_files");

            migrationBuilder.DropColumn(
                name: "file_name",
                table: "exported_files");

            migrationBuilder.DropColumn(
                name: "file_size_bytes",
                table: "exported_files");

            migrationBuilder.DropColumn(
                name: "job_id",
                table: "exported_files");

            migrationBuilder.DropColumn(
                name: "settings_json",
                table: "exported_files");

            migrationBuilder.DropColumn(
                name: "sha256_hash",
                table: "exported_files");

            migrationBuilder.DropColumn(
                name: "status",
                table: "exported_files");
        }
    }
}
