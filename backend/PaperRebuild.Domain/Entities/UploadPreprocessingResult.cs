using PaperRebuild.Domain.Enums;

namespace PaperRebuild.Domain.Entities;

public sealed class UploadPreprocessingResult
{
    public Guid Id { get; set; }
    public Guid UploadId { get; set; }
    public string AlgorithmVersion { get; set; } = string.Empty;
    public string ConfigHash { get; set; } = string.Empty;
    public string ConfigJson { get; set; } = "{}";
    public string SourceSha256Hash { get; set; } = string.Empty;
    public string WorkingStorageKey { get; set; } = string.Empty;
    public string PreviewStorageKey { get; set; } = string.Empty;
    public string ThumbnailStorageKey { get; set; } = string.Empty;
    public string WorkingSha256Hash { get; set; } = string.Empty;
    public double QualityScore { get; set; }
    public QualityStatus QualityStatus { get; set; } = QualityStatus.Good;
    public int WarningCount { get; set; }
    public string MetricsJson { get; set; } = "{}";
    public string WarningsJson { get; set; } = "[]";
    public string RetakeSuggestionsJson { get; set; } = "[]";
    public string CoordinateTransformJson { get; set; } = "{}";
    public double ProcessingMs { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public Upload Upload { get; set; } = null!;
}
