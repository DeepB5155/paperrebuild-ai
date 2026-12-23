using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PaperRebuild.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCandidateMatchReviewColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "edge_a_class",
                table: "candidate_matches",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "unknown");

            migrationBuilder.AddColumn<string>(
                name: "edge_b_class",
                table: "candidate_matches",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "unknown");

            migrationBuilder.AddColumn<int>(
                name: "rank_for_a",
                table: "candidate_matches",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "updated_at",
                table: "candidate_matches",
                type: "timestamp with time zone",
                nullable: false,
                defaultValueSql: "NOW()");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "edge_a_class",
                table: "candidate_matches");

            migrationBuilder.DropColumn(
                name: "edge_b_class",
                table: "candidate_matches");

            migrationBuilder.DropColumn(
                name: "rank_for_a",
                table: "candidate_matches");

            migrationBuilder.DropColumn(
                name: "updated_at",
                table: "candidate_matches");
        }
    }
}
