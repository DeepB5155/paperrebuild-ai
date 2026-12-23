using PaperRebuild.Domain.Enums;

namespace PaperRebuild.Domain.Entities;

public sealed class Upload
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid? PageId { get; set; }
    public string StorageKey { get; set; } = string.Empty;
    public string? WorkingStorageKey { get; set; }
    public string? SegmentationOverlayStorageKey { get; set; }
    public string OriginalFilename { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public long FileSize { get; set; }
    public string Sha256Hash { get; set; } = string.Empty;
    public UploadType UploadType { get; set; } = UploadType.Individual;
    public int? Width { get; set; }
    public int? Height { get; set; }
    public int? ExifOrientation { get; set; }
    public int VersionNumber { get; set; } = 1;
    public Guid? ReplacedByUploadId { get; set; }
    public bool IsDeleted { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public string? IdempotencyKey { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public Project Project { get; set; } = null!;
    public DocumentPage? Page { get; set; }
    public UploadPreprocessingResult? PreprocessingResult { get; set; }
    public ICollection<Fragment> Fragments { get; set; } = new List<Fragment>();
}
