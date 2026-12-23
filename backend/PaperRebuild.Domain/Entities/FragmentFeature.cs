namespace PaperRebuild.Domain.Entities;

public sealed class FragmentFeature
{
    public Guid Id { get; set; }
    public Guid FragmentId { get; set; }
    public string? OcrText { get; set; }
    public string? OcrDataJson { get; set; }
    public string? EdgeFeaturesJson { get; set; }
    public string? GeometryFeaturesJson { get; set; }
    public string? VisualFeaturesJson { get; set; }
    public string? QualityIndicatorsJson { get; set; }
    public string? DebugOverlayStorageKey { get; set; }
    public string? FeatureHash { get; set; }
    public double ProcessingMs { get; set; }
    public string FeatureVersion { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public Fragment Fragment { get; set; } = null!;
}
