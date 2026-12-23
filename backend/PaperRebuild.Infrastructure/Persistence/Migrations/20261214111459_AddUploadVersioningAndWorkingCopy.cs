using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PaperRebuild.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddUploadVersioningAndWorkingCopy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_uploads_project_idempotency",
                table: "uploads");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "deleted_at",
                table: "uploads",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "exif_orientation",
                table: "uploads",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_deleted",
                table: "uploads",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "replaced_by_upload_id",
                table: "uploads",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "version_number",
                table: "uploads",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<string>(
                name: "working_storage_key",
                table: "uploads",
                type: "text",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_uploads_project_active",
                table: "uploads",
                columns: new[] { "project_id", "is_deleted" });

            migrationBuilder.CreateIndex(
                name: "ux_uploads_project_idempotency",
                table: "uploads",
                columns: new[] { "project_id", "idempotency_key" },
                unique: true,
                filter: "idempotency_key IS NOT NULL AND is_deleted = false");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_uploads_project_active",
                table: "uploads");

            migrationBuilder.DropIndex(
                name: "ux_uploads_project_idempotency",
                table: "uploads");

            migrationBuilder.DropColumn(
                name: "deleted_at",
                table: "uploads");

            migrationBuilder.DropColumn(
                name: "exif_orientation",
                table: "uploads");

            migrationBuilder.DropColumn(
                name: "is_deleted",
                table: "uploads");

            migrationBuilder.DropColumn(
                name: "replaced_by_upload_id",
                table: "uploads");

            migrationBuilder.DropColumn(
                name: "version_number",
                table: "uploads");

            migrationBuilder.DropColumn(
                name: "working_storage_key",
                table: "uploads");

            migrationBuilder.CreateIndex(
                name: "ux_uploads_project_idempotency",
                table: "uploads",
                columns: new[] { "project_id", "idempotency_key" },
                unique: true,
                filter: "idempotency_key IS NOT NULL");
        }
    }
}
