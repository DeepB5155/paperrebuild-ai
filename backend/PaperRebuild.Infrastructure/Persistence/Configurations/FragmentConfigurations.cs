using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PaperRebuild.Domain.Entities;
using PaperRebuild.Domain.Enums;

namespace PaperRebuild.Infrastructure.Persistence.Configurations;

public sealed class FragmentConfiguration : IEntityTypeConfiguration<Fragment>
{
    public void Configure(EntityTypeBuilder<Fragment> builder)
    {
        builder.ToTable("fragments");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        builder.Property(x => x.PageId).HasColumnName("page_id").IsRequired();
        builder.Property(x => x.UploadId).HasColumnName("upload_id").IsRequired();
        builder.Property(x => x.FragmentCode).HasColumnName("fragment_code").HasMaxLength(40).IsRequired();
        builder.Property(x => x.ImageStorageKey).HasColumnName("image_storage_key").IsRequired();
        builder.Property(x => x.MaskStorageKey).HasColumnName("mask_storage_key");
        builder.Property(x => x.BoundaryJson).HasColumnName("boundary_json").HasColumnType("jsonb");
        builder.Property(x => x.EdgeType).HasColumnName("edge_type").HasMaxLength(20)
            .HasConversion(new SnakeCaseEnumConverter<EdgeType>()).HasDefaultValue(EdgeType.Unknown);
        builder.Property(x => x.Width).HasColumnName("width");
        builder.Property(x => x.Height).HasColumnName("height");
        builder.Property(x => x.SourceX).HasColumnName("source_x").HasDefaultValue(0).IsRequired();
        builder.Property(x => x.SourceY).HasColumnName("source_y").HasDefaultValue(0).IsRequired();
        builder.Property(x => x.SourceWidth).HasColumnName("source_width").HasDefaultValue(0).IsRequired();
        builder.Property(x => x.SourceHeight).HasColumnName("source_height").HasDefaultValue(0).IsRequired();
        builder.Property(x => x.TransformJson).HasColumnName("transform_json").HasColumnType("jsonb").HasDefaultValue("{}").IsRequired();
        builder.Property(x => x.AlgorithmVersion).HasColumnName("algorithm_version").HasMaxLength(40);
        builder.Property(x => x.LineageJson).HasColumnName("lineage_json").HasColumnType("jsonb");
        builder.Property(x => x.IsTouchingSplit).HasColumnName("is_touching_split").HasDefaultValue(false).IsRequired();
        builder.Property(x => x.IsOverlappingSuspect).HasColumnName("is_overlapping_suspect").HasDefaultValue(false).IsRequired();
        builder.Property(x => x.IsDeleted).HasColumnName("is_deleted").HasDefaultValue(false).IsRequired();
        builder.Property(x => x.DeletedAt).HasColumnName("deleted_at");
        builder.Property(x => x.RotationHint).HasColumnName("rotation_hint");
        builder.Property(x => x.QualityScore).HasColumnName("quality_score");
        builder.Property(x => x.DetectionStatus).HasColumnName("detection_status").HasMaxLength(30)
            .HasConversion(new SnakeCaseEnumConverter<FragmentDetectionStatus>())
            .HasDefaultValue(FragmentDetectionStatus.Detected);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("NOW()");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasDefaultValueSql("NOW()");

        builder.HasOne(x => x.Page)
            .WithMany(p => p.Fragments)
            .HasForeignKey(x => x.PageId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.Upload)
            .WithMany(u => u.Fragments)
            .HasForeignKey(x => x.UploadId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.PageId, x.FragmentCode })
            .IsUnique()
            .HasFilter("is_deleted = false")
            .HasDatabaseName("ux_fragments_page_code");
        builder.HasIndex(x => new { x.PageId, x.IsDeleted }).HasDatabaseName("ix_fragments_page_active");
        builder.HasIndex(x => x.UploadId).HasDatabaseName("ix_fragments_upload_id");
    }
}

public sealed class FragmentFeatureConfiguration : IEntityTypeConfiguration<FragmentFeature>
{
    public void Configure(EntityTypeBuilder<FragmentFeature> builder)
    {
        builder.ToTable("fragment_features");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        builder.Property(x => x.FragmentId).HasColumnName("fragment_id").IsRequired();
        builder.Property(x => x.OcrText).HasColumnName("ocr_text");
        builder.Property(x => x.OcrDataJson).HasColumnName("ocr_data").HasColumnType("jsonb");
        builder.Property(x => x.EdgeFeaturesJson).HasColumnName("edge_features").HasColumnType("jsonb");
        builder.Property(x => x.GeometryFeaturesJson).HasColumnName("geometry_features").HasColumnType("jsonb");
        builder.Property(x => x.VisualFeaturesJson).HasColumnName("visual_features").HasColumnType("jsonb");
        builder.Property(x => x.QualityIndicatorsJson).HasColumnName("quality_indicators").HasColumnType("jsonb");
        builder.Property(x => x.DebugOverlayStorageKey).HasColumnName("debug_overlay_storage_key");
        builder.Property(x => x.FeatureHash).HasColumnName("feature_hash").HasColumnType("char(64)");
        builder.Property(x => x.ProcessingMs).HasColumnName("processing_ms").HasDefaultValue(0.0).IsRequired();
        builder.Property(x => x.FeatureVersion).HasColumnName("feature_version").HasMaxLength(40).IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("NOW()");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasDefaultValueSql("NOW()");

        builder.HasOne(x => x.Fragment)
            .WithMany(f => f.Features)
            .HasForeignKey(x => x.FragmentId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => new { x.FragmentId, x.FeatureVersion }).IsUnique().HasDatabaseName("ux_fragment_features_fragment_version");
        builder.HasIndex(x => x.FragmentId).HasDatabaseName("ix_features_fragment_id");
    }
}
