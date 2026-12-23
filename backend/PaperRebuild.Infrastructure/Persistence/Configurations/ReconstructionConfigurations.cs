using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PaperRebuild.Domain.Entities;
using PaperRebuild.Domain.Enums;

namespace PaperRebuild.Infrastructure.Persistence.Configurations;

public sealed class ReconstructionJobConfiguration : IEntityTypeConfiguration<ReconstructionJob>
{
    public void Configure(EntityTypeBuilder<ReconstructionJob> builder)
    {
        builder.ToTable("reconstruction_jobs", t =>
        {
            t.HasCheckConstraint("ck_reconstruction_jobs_progress_range", "progress_percent >= 0 AND progress_percent <= 100");
        });

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        builder.Property(x => x.PageId).HasColumnName("page_id").IsRequired();
        builder.Property(x => x.JobType).HasColumnName("job_type").HasMaxLength(50).HasDefaultValue("reconstruction").IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(30)
            .HasConversion(new SnakeCaseEnumConverter<JobStatus>()).HasDefaultValue(JobStatus.Queued);
        builder.Property(x => x.ProgressPercent).HasColumnName("progress_percent").HasDefaultValue((short)0);
        builder.Property(x => x.CurrentStage).HasColumnName("current_stage").HasMaxLength(80);
        builder.Property(x => x.ConfigJson).HasColumnName("config_json").HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb").IsRequired();
        builder.Property(x => x.AlgorithmVersion).HasColumnName("algorithm_version").HasMaxLength(60);
        builder.Property(x => x.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(128);
        builder.Property(x => x.RetryCount).HasColumnName("retry_count").HasDefaultValue(0);
        builder.Property(x => x.CorrelationId).HasColumnName("correlation_id").HasMaxLength(64);
        builder.Property(x => x.ErrorCode).HasColumnName("error_code").HasMaxLength(80);
        builder.Property(x => x.ErrorMessage).HasColumnName("error_message");
        builder.Property(x => x.StartedAt).HasColumnName("started_at");
        builder.Property(x => x.CompletedAt).HasColumnName("completed_at");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("NOW()");

        builder.HasOne(x => x.Page)
            .WithMany(p => p.ReconstructionJobs)
            .HasForeignKey(x => x.PageId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => new { x.PageId, x.Status }).HasDatabaseName("ix_jobs_page_status");
        builder.HasIndex(x => new { x.PageId, x.IdempotencyKey })
            .IsUnique()
            .HasFilter("idempotency_key IS NOT NULL")
            .HasDatabaseName("ux_jobs_page_idempotency");
    }
}

public sealed class CandidateMatchConfiguration : IEntityTypeConfiguration<CandidateMatch>
{
    public void Configure(EntityTypeBuilder<CandidateMatch> builder)
    {
        builder.ToTable("candidate_matches", t =>
        {
            t.HasCheckConstraint("ck_candidate_matches_distinct_fragments", "fragment_a_id <> fragment_b_id");
        });

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        builder.Property(x => x.JobId).HasColumnName("job_id").IsRequired();
        builder.Property(x => x.FragmentAId).HasColumnName("fragment_a_id").IsRequired();
        builder.Property(x => x.FragmentBId).HasColumnName("fragment_b_id").IsRequired();
        builder.Property(x => x.Score).HasColumnName("score").IsRequired();
        builder.Property(x => x.ScoreBreakdownJson).HasColumnName("score_breakdown").HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb").IsRequired();
        builder.Property(x => x.TransformationJson).HasColumnName("transformation_json").HasColumnType("jsonb");
        builder.Property(x => x.RankForA).HasColumnName("rank_for_a").HasDefaultValue(1).IsRequired();
        builder.Property(x => x.EdgeAClass).HasColumnName("edge_a_class").HasMaxLength(20).HasDefaultValue("unknown").IsRequired();
        builder.Property(x => x.EdgeBClass).HasColumnName("edge_b_class").HasMaxLength(20).HasDefaultValue("unknown").IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(20)
            .HasConversion(new SnakeCaseEnumConverter<CandidateMatchStatus>()).HasDefaultValue(CandidateMatchStatus.Proposed);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("NOW()");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasDefaultValueSql("NOW()");

        builder.HasOne(x => x.Job)
            .WithMany(j => j.CandidateMatches)
            .HasForeignKey(x => x.JobId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.FragmentA)
            .WithMany()
            .HasForeignKey(x => x.FragmentAId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.FragmentB)
            .WithMany()
            .HasForeignKey(x => x.FragmentBId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => new { x.JobId, x.Score })
            .IsDescending(false, true)
            .HasDatabaseName("ix_matches_job_score");
    }
}

public sealed class ReconstructionVersionConfiguration : IEntityTypeConfiguration<ReconstructionVersion>
{
    public void Configure(EntityTypeBuilder<ReconstructionVersion> builder)
    {
        builder.ToTable("reconstruction_versions", t =>
        {
            t.HasCheckConstraint("ck_reconstruction_versions_number_positive", "version_number >= 1");
        });

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        builder.Property(x => x.JobId).HasColumnName("job_id").IsRequired();
        builder.Property(x => x.VersionNumber).HasColumnName("version_number").IsRequired();
        builder.Property(x => x.OriginalOutputStorageKey).HasColumnName("original_output_storage_key");
        builder.Property(x => x.EnhancedOutputStorageKey).HasColumnName("enhanced_output_storage_key");
        builder.Property(x => x.MetadataJson).HasColumnName("metadata_json").HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb").IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("NOW()");
        builder.Property(x => x.CreatedByUserId).HasColumnName("created_by");

        builder.HasOne(x => x.Job)
            .WithMany(j => j.Versions)
            .HasForeignKey(x => x.JobId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.CreatedByUser)
            .WithMany()
            .HasForeignKey(x => x.CreatedByUserId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(x => new { x.JobId, x.VersionNumber }).IsUnique().HasDatabaseName("ux_versions_job_number");
    }
}

public sealed class FragmentPlacementConfiguration : IEntityTypeConfiguration<FragmentPlacement>
{
    public void Configure(EntityTypeBuilder<FragmentPlacement> builder)
    {
        builder.ToTable("fragment_placements");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        builder.Property(x => x.VersionId).HasColumnName("version_id").IsRequired();
        builder.Property(x => x.FragmentId).HasColumnName("fragment_id").IsRequired();
        builder.Property(x => x.X).HasColumnName("x").IsRequired();
        builder.Property(x => x.Y).HasColumnName("y").IsRequired();
        builder.Property(x => x.Rotation).HasColumnName("rotation").HasDefaultValue(0.0).IsRequired();
        builder.Property(x => x.Scale).HasColumnName("scale").HasDefaultValue(1.0).IsRequired();
        builder.Property(x => x.Confidence).HasColumnName("confidence");
        builder.Property(x => x.IsLocked).HasColumnName("is_locked").HasDefaultValue(false);
        builder.Property(x => x.IsVerified).HasColumnName("is_verified").HasDefaultValue(false);
        builder.Property(x => x.PlacementSource).HasColumnName("placement_source").HasMaxLength(20)
            .HasConversion(new SnakeCaseEnumConverter<PlacementSource>()).HasDefaultValue(PlacementSource.Automatic);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("NOW()");

        builder.HasOne(x => x.Version)
            .WithMany(v => v.Placements)
            .HasForeignKey(x => x.VersionId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.Fragment)
            .WithMany(f => f.Placements)
            .HasForeignKey(x => x.FragmentId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => new { x.VersionId, x.FragmentId }).IsUnique().HasDatabaseName("ux_placements_version_fragment");
        builder.HasIndex(x => x.VersionId).HasDatabaseName("ix_placements_version");
    }
}
