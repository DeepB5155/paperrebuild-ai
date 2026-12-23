using PaperRebuild.Domain.Enums;

namespace PaperRebuild.Domain.Entities;

public sealed class Fragment
{
    public Guid Id { get; set; }
    public Guid PageId { get; set; }
    public Guid UploadId { get; set; }
    public string FragmentCode { get; set; } = string.Empty;
    public string ImageStorageKey { get; set; } = string.Empty;
    public string? MaskStorageKey { get; set; }
    public string? BoundaryJson { get; set; }
    public EdgeType EdgeType { get; set; } = EdgeType.Unknown;
    public int? Width { get; set; }
    public int? Height { get; set; }
    public int SourceX { get; set; }
    public int SourceY { get; set; }
    public int SourceWidth { get; set; }
    public int SourceHeight { get; set; }
    public string TransformJson { get; set; } = "{}";
    public string? AlgorithmVersion { get; set; }
    public string? LineageJson { get; set; }
    public bool IsTouchingSplit { get; set; }
    public bool IsOverlappingSuspect { get; set; }
    public bool IsDeleted { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public double? RotationHint { get; set; }
    public double? QualityScore { get; set; }
    public FragmentDetectionStatus DetectionStatus { get; set; } = FragmentDetectionStatus.Detected;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public DocumentPage Page { get; set; } = null!;
    public Upload Upload { get; set; } = null!;
    public ICollection<FragmentFeature> Features { get; set; } = new List<FragmentFeature>();
    public ICollection<FragmentPlacement> Placements { get; set; } = new List<FragmentPlacement>();
}
