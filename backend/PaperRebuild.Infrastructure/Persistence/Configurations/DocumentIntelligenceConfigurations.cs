using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PaperRebuild.Domain.Entities;

namespace PaperRebuild.Infrastructure.Persistence.Configurations;

public sealed class DocumentPageIntelligenceConfiguration : IEntityTypeConfiguration<DocumentPageIntelligence>
{
    public void Configure(EntityTypeBuilder<DocumentPageIntelligence> builder)
    {
        builder.ToTable("document_page_intelligences");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        builder.Property(x => x.ProjectId).HasColumnName("project_id").IsRequired();
        builder.Property(x => x.PageId).HasColumnName("page_id").IsRequired();
        builder.Property(x => x.VersionId).HasColumnName("version_id");
        builder.Property(x => x.AlgorithmVersion).HasColumnName("algorithm_version").HasMaxLength(40).IsRequired();
        builder.Property(x => x.Category).HasColumnName("category").HasMaxLength(60).IsRequired();
        builder.Property(x => x.CategoryConfidence).HasColumnName("category_confidence").IsRequired();
        builder.Property(x => x.IsCategoryAdvisory).HasColumnName("is_category_advisory").HasDefaultValue(true).IsRequired();
        builder.Property(x => x.CategoryKeywordsJson).HasColumnName("category_keywords_json").HasColumnType("jsonb").HasDefaultValueSql("'[]'::jsonb").IsRequired();
        builder.Property(x => x.CategoryExplanation).HasColumnName("category_explanation").HasDefaultValue("").IsRequired();
        builder.Property(x => x.TablesJson).HasColumnName("tables_json").HasColumnType("jsonb").HasDefaultValueSql("'[]'::jsonb").IsRequired();
        builder.Property(x => x.FullPageText).HasColumnName("full_page_text").HasDefaultValue("").IsRequired();
        builder.Property(x => x.OriginalPixelsNote).HasColumnName("original_pixels_note").HasDefaultValue("").IsRequired();
        builder.Property(x => x.ProcessingMs).HasColumnName("processing_ms").HasDefaultValue(0.0).IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("NOW()").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasDefaultValueSql("NOW()").IsRequired();

        builder.HasOne(x => x.Project)
            .WithMany()
            .HasForeignKey(x => x.ProjectId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.Page)
            .WithMany()
            .HasForeignKey(x => x.PageId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.Version)
            .WithMany()
            .HasForeignKey(x => x.VersionId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(x => x.PageId).IsUnique().HasDatabaseName("ux_document_page_intelligences_page_id");
        builder.HasIndex(x => x.ProjectId).HasDatabaseName("ix_document_page_intelligences_project_id");
    }
}

public sealed class DocumentTextRegionConfiguration : IEntityTypeConfiguration<DocumentTextRegion>
{
    public void Configure(EntityTypeBuilder<DocumentTextRegion> builder)
    {
        builder.ToTable("document_text_regions");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        builder.Property(x => x.IntelligenceId).HasColumnName("intelligence_id").IsRequired();
        builder.Property(x => x.ProjectId).HasColumnName("project_id").IsRequired();
        builder.Property(x => x.PageId).HasColumnName("page_id").IsRequired();
        builder.Property(x => x.PageNumber).HasColumnName("page_number").IsRequired();
        builder.Property(x => x.FragmentId).HasColumnName("fragment_id").IsRequired();
        builder.Property(x => x.FragmentCode).HasColumnName("fragment_code").HasMaxLength(64).IsRequired();
        builder.Property(x => x.ExternalRegionId).HasColumnName("external_region_id").HasMaxLength(128).IsRequired();
        builder.Property(x => x.OcrText).HasColumnName("ocr_text").HasDefaultValue("").IsRequired();
        builder.Property(x => x.DisplayText).HasColumnName("display_text").HasDefaultValue("").IsRequired();
        builder.Property(x => x.Confidence).HasColumnName("confidence").IsRequired();
        builder.Property(x => x.PageX).HasColumnName("page_x").IsRequired();
        builder.Property(x => x.PageY).HasColumnName("page_y").IsRequired();
        builder.Property(x => x.PageWidth).HasColumnName("page_width").IsRequired();
        builder.Property(x => x.PageHeight).HasColumnName("page_height").IsRequired();
        builder.Property(x => x.IsUserCorrected).HasColumnName("is_user_corrected").HasDefaultValue(false).IsRequired();
        builder.Property(x => x.CorrectionNote).HasColumnName("correction_note");
        builder.Property(x => x.CorrectedByUserId).HasColumnName("corrected_by_user_id");
        builder.Property(x => x.CorrectedAt).HasColumnName("corrected_at");
        builder.Property(x => x.SourceLayer).HasColumnName("source_layer").HasMaxLength(60).HasDefaultValue("ocr_transcription_derived").IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("NOW()").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasDefaultValueSql("NOW()").IsRequired();

        builder.HasOne(x => x.Intelligence)
            .WithMany(i => i.TextRegions)
            .HasForeignKey(x => x.IntelligenceId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.Project)
            .WithMany()
            .HasForeignKey(x => x.ProjectId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.Page)
            .WithMany()
            .HasForeignKey(x => x.PageId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.Fragment)
            .WithMany()
            .HasForeignKey(x => x.FragmentId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.CorrectedByUser)
            .WithMany()
            .HasForeignKey(x => x.CorrectedByUserId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(x => new { x.IntelligenceId, x.ExternalRegionId })
            .IsUnique()
            .HasDatabaseName("ux_document_text_regions_intel_external_id");

        builder.HasIndex(x => new { x.ProjectId, x.PageNumber })
            .HasDatabaseName("ix_document_text_regions_project_page");
    }
}
