using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PaperRebuild.Domain.Entities;
using PaperRebuild.Domain.Enums;

namespace PaperRebuild.Infrastructure.Persistence.Configurations;

public sealed class ProjectConfiguration : IEntityTypeConfiguration<Project>
{
    public void Configure(EntityTypeBuilder<Project> builder)
    {
        builder.ToTable("projects");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        builder.Property(x => x.UserId).HasColumnName("user_id").IsRequired();
        builder.Property(x => x.Name).HasColumnName("name").HasMaxLength(200).IsRequired();
        builder.Property(x => x.Description).HasColumnName("description");
        builder.Property(x => x.InputMode).HasColumnName("input_mode").HasMaxLength(20)
            .HasConversion(new SnakeCaseEnumConverter<InputMode>()).IsRequired();
        builder.Property(x => x.OutputMode).HasColumnName("output_mode").HasMaxLength(20)
            .HasConversion(new SnakeCaseEnumConverter<OutputMode>()).IsRequired();
        builder.Property(x => x.PageMode).HasColumnName("page_mode").HasMaxLength(20)
            .HasConversion(new SnakeCaseEnumConverter<PageMode>()).IsRequired();
        builder.Property(x => x.CutType).HasColumnName("cut_type").HasMaxLength(20)
            .HasConversion(new SnakeCaseEnumConverter<CutType>()).IsRequired();
        builder.Property(x => x.ContentTypesJson).HasColumnName("content_types").HasColumnType("jsonb")
            .HasDefaultValueSql("'[]'::jsonb").IsRequired();
        builder.Property(x => x.DefaultPageSize).HasColumnName("default_page_size").HasMaxLength(30);
        builder.Property(x => x.DefaultPageWidth).HasColumnName("default_page_width");
        builder.Property(x => x.DefaultPageHeight).HasColumnName("default_page_height");
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(30)
            .HasConversion(new SnakeCaseEnumConverter<ProjectStatus>()).HasDefaultValue(ProjectStatus.Draft);
        builder.Property(x => x.IsArchived).HasColumnName("is_archived").HasDefaultValue(false);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("NOW()");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasDefaultValueSql("NOW()");

        builder.HasOne(x => x.User)
            .WithMany(u => u.Projects)
            .HasForeignKey(x => x.UserId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => x.UserId).HasDatabaseName("ix_projects_user_id");
        builder.HasIndex(x => new { x.UserId, x.Status }).HasDatabaseName("ix_projects_user_status");
    }
}

public sealed class DocumentPageConfiguration : IEntityTypeConfiguration<DocumentPage>
{
    public void Configure(EntityTypeBuilder<DocumentPage> builder)
    {
        builder.ToTable("document_pages", t =>
        {
            t.HasCheckConstraint("ck_document_pages_page_number_positive", "page_number >= 1");
            t.HasCheckConstraint("ck_document_pages_dimensions_positive", "(width IS NULL OR width > 0) AND (height IS NULL OR height > 0)");
        });

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        builder.Property(x => x.ProjectId).HasColumnName("project_id").IsRequired();
        builder.Property(x => x.PageNumber).HasColumnName("page_number").IsRequired();
        builder.Property(x => x.PageSize).HasColumnName("page_size").HasMaxLength(30);
        builder.Property(x => x.Width).HasColumnName("width");
        builder.Property(x => x.Height).HasColumnName("height");
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(30)
            .HasConversion(new SnakeCaseEnumConverter<PageStatus>()).HasDefaultValue(PageStatus.Draft);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("NOW()");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasDefaultValueSql("NOW()");

        builder.HasOne(x => x.Project)
            .WithMany(p => p.Pages)
            .HasForeignKey(x => x.ProjectId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => new { x.ProjectId, x.PageNumber }).IsUnique().HasDatabaseName("ux_document_pages_project_page_number");
        builder.HasIndex(x => x.ProjectId).HasDatabaseName("ix_pages_project_id");
    }
}

public sealed class UploadConfiguration : IEntityTypeConfiguration<Upload>
{
    public void Configure(EntityTypeBuilder<Upload> builder)
    {
        builder.ToTable("uploads", t =>
        {
            t.HasCheckConstraint("ck_uploads_file_size_positive", "file_size > 0");
        });

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        builder.Property(x => x.ProjectId).HasColumnName("project_id").IsRequired();
        builder.Property(x => x.PageId).HasColumnName("page_id");
        builder.Property(x => x.StorageKey).HasColumnName("storage_key").IsRequired();
        builder.Property(x => x.WorkingStorageKey).HasColumnName("working_storage_key");
        builder.Property(x => x.SegmentationOverlayStorageKey).HasColumnName("segmentation_overlay_storage_key");
        builder.Property(x => x.OriginalFilename).HasColumnName("original_filename").IsRequired();
        builder.Property(x => x.ContentType).HasColumnName("content_type").HasMaxLength(100).IsRequired();
        builder.Property(x => x.FileSize).HasColumnName("file_size").IsRequired();
        builder.Property(x => x.Sha256Hash).HasColumnName("sha256_hash").HasColumnType("char(64)").IsRequired();
        builder.Property(x => x.UploadType).HasColumnName("upload_type").HasMaxLength(20)
            .HasConversion(new SnakeCaseEnumConverter<UploadType>()).IsRequired();
        builder.Property(x => x.Width).HasColumnName("width");
        builder.Property(x => x.Height).HasColumnName("height");
        builder.Property(x => x.ExifOrientation).HasColumnName("exif_orientation");
        builder.Property(x => x.VersionNumber).HasColumnName("version_number").HasDefaultValue(1).IsRequired();
        builder.Property(x => x.ReplacedByUploadId).HasColumnName("replaced_by_upload_id");
        builder.Property(x => x.IsDeleted).HasColumnName("is_deleted").HasDefaultValue(false).IsRequired();
        builder.Property(x => x.DeletedAt).HasColumnName("deleted_at");
        builder.Property(x => x.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(128);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("NOW()");

        builder.HasOne(x => x.Project)
            .WithMany(p => p.Uploads)
            .HasForeignKey(x => x.ProjectId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.Page)
            .WithMany(p => p.Uploads)
            .HasForeignKey(x => x.PageId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(x => new { x.ProjectId, x.IsDeleted }).HasDatabaseName("ix_uploads_project_active");
        builder.HasIndex(x => new { x.ProjectId, x.Sha256Hash }).HasDatabaseName("ix_uploads_project_hash");
        builder.HasIndex(x => new { x.ProjectId, x.IdempotencyKey })
            .IsUnique()
            .HasFilter("idempotency_key IS NOT NULL AND is_deleted = false")
            .HasDatabaseName("ux_uploads_project_idempotency");
    }
}

public sealed class UploadPreprocessingResultConfiguration : IEntityTypeConfiguration<UploadPreprocessingResult>
{
    public void Configure(EntityTypeBuilder<UploadPreprocessingResult> builder)
    {
        builder.ToTable("upload_preprocessing_results");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        builder.Property(x => x.UploadId).HasColumnName("upload_id").IsRequired();
        builder.Property(x => x.AlgorithmVersion).HasColumnName("algorithm_version").HasMaxLength(32).IsRequired();
        builder.Property(x => x.ConfigHash).HasColumnName("config_hash").HasColumnType("char(64)").IsRequired();
        builder.Property(x => x.ConfigJson).HasColumnName("config_json").HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.SourceSha256Hash).HasColumnName("source_sha256_hash").HasColumnType("char(64)").IsRequired();
        builder.Property(x => x.WorkingStorageKey).HasColumnName("working_storage_key").IsRequired();
        builder.Property(x => x.PreviewStorageKey).HasColumnName("preview_storage_key").IsRequired();
        builder.Property(x => x.ThumbnailStorageKey).HasColumnName("thumbnail_storage_key").IsRequired();
        builder.Property(x => x.WorkingSha256Hash).HasColumnName("working_sha256_hash").HasColumnType("char(64)").IsRequired();
        builder.Property(x => x.QualityScore).HasColumnName("quality_score").IsRequired();
        builder.Property(x => x.QualityStatus).HasColumnName("quality_status").HasMaxLength(20)
            .HasConversion(new SnakeCaseEnumConverter<QualityStatus>()).IsRequired();
        builder.Property(x => x.WarningCount).HasColumnName("warning_count").HasDefaultValue(0).IsRequired();
        builder.Property(x => x.MetricsJson).HasColumnName("metrics_json").HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.WarningsJson).HasColumnName("warnings_json").HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.RetakeSuggestionsJson).HasColumnName("retake_suggestions_json").HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.CoordinateTransformJson).HasColumnName("coordinate_transform_json").HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.ProcessingMs).HasColumnName("processing_ms").IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("NOW()");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasDefaultValueSql("NOW()");

        builder.HasOne(x => x.Upload)
            .WithOne(u => u.PreprocessingResult)
            .HasForeignKey<UploadPreprocessingResult>(x => x.UploadId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => x.UploadId).IsUnique().HasDatabaseName("ux_upload_preprocessing_upload_id");
        builder.HasIndex(x => x.QualityStatus).HasDatabaseName("ix_upload_preprocessing_quality_status");
    }
}
