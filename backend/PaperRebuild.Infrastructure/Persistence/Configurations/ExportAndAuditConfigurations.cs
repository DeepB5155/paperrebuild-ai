using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PaperRebuild.Domain.Entities;
using PaperRebuild.Domain.Enums;

namespace PaperRebuild.Infrastructure.Persistence.Configurations;

public sealed class ExportedFileConfiguration : IEntityTypeConfiguration<ExportedFile>
{
    public void Configure(EntityTypeBuilder<ExportedFile> builder)
    {
        builder.ToTable("exported_files");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        builder.Property(x => x.ProjectId).HasColumnName("project_id").IsRequired();
        builder.Property(x => x.VersionId).HasColumnName("version_id").IsRequired();
        builder.Property(x => x.JobId).HasColumnName("job_id");
        builder.Property(x => x.Format).HasColumnName("format").HasMaxLength(10)
            .HasConversion(new SnakeCaseEnumConverter<ExportFormat>()).IsRequired();
        builder.Property(x => x.OutputType).HasColumnName("output_type").HasMaxLength(20)
            .HasConversion(new SnakeCaseEnumConverter<ExportOutputType>()).IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(24)
            .HasConversion(new SnakeCaseEnumConverter<JobStatus>()).HasDefaultValue(JobStatus.Completed).IsRequired();
        builder.Property(x => x.StorageKey).HasColumnName("storage_key").IsRequired();
        builder.Property(x => x.FileName).HasColumnName("file_name").HasMaxLength(255).HasDefaultValue("").IsRequired();
        builder.Property(x => x.ContentType).HasColumnName("content_type").HasMaxLength(100).HasDefaultValue("application/octet-stream").IsRequired();
        builder.Property(x => x.FileSizeBytes).HasColumnName("file_size_bytes").HasDefaultValue(0L).IsRequired();
        builder.Property(x => x.Sha256Hash).HasColumnName("sha256_hash").HasMaxLength(64);
        builder.Property(x => x.SettingsJson).HasColumnName("settings_json").HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb").IsRequired();
        builder.Property(x => x.ErrorMessage).HasColumnName("error_message");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("NOW()");

        builder.HasOne(x => x.Job)
            .WithMany()
            .HasForeignKey(x => x.JobId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasOne(x => x.Project)
            .WithMany(p => p.ExportedFiles)
            .HasForeignKey(x => x.ProjectId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.Version)
            .WithMany(v => v.ExportedFiles)
            .HasForeignKey(x => x.VersionId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => new { x.ProjectId, x.VersionId }).HasDatabaseName("ix_exported_files_project_version");
    }
}

public sealed class AuditEventConfiguration : IEntityTypeConfiguration<AuditEvent>
{
    public void Configure(EntityTypeBuilder<AuditEvent> builder)
    {
        builder.ToTable("audit_events");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        builder.Property(x => x.UserId).HasColumnName("user_id");
        builder.Property(x => x.ProjectId).HasColumnName("project_id");
        builder.Property(x => x.Action).HasColumnName("action").HasMaxLength(100).IsRequired();
        builder.Property(x => x.EntityType).HasColumnName("entity_type").HasMaxLength(60).IsRequired();
        builder.Property(x => x.EntityId).HasColumnName("entity_id");
        builder.Property(x => x.MetadataJson).HasColumnName("metadata_json").HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb").IsRequired();
        builder.Property(x => x.CorrelationId).HasColumnName("correlation_id").HasMaxLength(64);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("NOW()");

        builder.HasOne(x => x.User)
            .WithMany()
            .HasForeignKey(x => x.UserId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasOne(x => x.Project)
            .WithMany()
            .HasForeignKey(x => x.ProjectId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(x => new { x.ProjectId, x.CreatedAt })
            .IsDescending(false, true)
            .HasDatabaseName("ix_audit_events_project_created");

        builder.HasIndex(x => new { x.UserId, x.CreatedAt })
            .IsDescending(false, true)
            .HasDatabaseName("ix_audit_events_user_created");
    }
}
