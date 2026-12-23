using PaperRebuild.Domain.Enums;

namespace PaperRebuild.Application.DTOs;

public sealed record PreprocessConfigDto(
    bool ApplyExifOrientation = true,
    bool ApplyPerspectiveCorrection = true,
    double PerspectiveMinSkewDeg = 2.5,
    bool NormalizeColorSpace = true,
    int PreviewMaxDim = 1600,
    int ThumbnailMaxDim = 320,
    double BlurThreshold = 80.0,
    int MinDimensionWarningPx = 400,
    double MinContrastRms = 28.0,
    double MaxGlareRatio = 0.08,
    double MaxShadowImbalance = 0.25,
    double MaxPerspectiveSkewDeg = 12.0);

public sealed record PreprocessUploadRequest(
    bool Force = false,
    PreprocessConfigDto? Config = null);

public sealed record QualityWarningDto(
    string Code,
    string Severity,
    string Metric,
    double Value,
    double Threshold,
    string Message,
    string RetakeSuggestion);

public sealed record QualityMetricsDto(
    int OriginalWidth,
    int OriginalHeight,
    int WorkingWidth,
    int WorkingHeight,
    int Channels,
    string ColorMode,
    int ExifOrientation,
    double BlurLaplacianVariance,
    double SharpnessScore,
    double MeanBrightness,
    double UnderexposedRatio,
    double OverexposedRatio,
    double ExposureScore,
    double ContrastRms,
    double DynamicRangeP5P95,
    double ContrastScore,
    double GlareRatio,
    double GlareScore,
    double ShadowImbalance,
    double ShadowScore,
    double BackgroundUniformity,
    double EstimatedForegroundRatio,
    double PaperBackgroundContrast,
    double PerspectiveSkewDeg,
    double PerspectiveDistortionScore,
    bool PerspectiveCorrected,
    double QualityScore,
    string QualityStatus);

public sealed record CoordinateTransformDto(
    int OriginalWidth,
    int OriginalHeight,
    int ExifOrientation,
    int OrientedWidth,
    int OrientedHeight,
    int WorkingWidth,
    int WorkingHeight,
    IReadOnlyList<IReadOnlyList<double>> OriginalToWorkingMatrix,
    IReadOnlyList<IReadOnlyList<double>> WorkingToOriginalMatrix,
    IReadOnlyList<string> Operations);

public sealed record UploadQualityReportDto(
    Guid UploadId,
    Guid ProjectId,
    string AlgorithmVersion,
    string ConfigHash,
    string SourceSha256,
    string WorkingSha256,
    double QualityScore,
    QualityStatus QualityStatus,
    bool HasThumbnail,
    bool HasPreview,
    QualityMetricsDto Metrics,
    IReadOnlyList<QualityWarningDto> Warnings,
    IReadOnlyList<string> RetakeSuggestions,
    CoordinateTransformDto CoordinateTransform,
    double ProcessingMs,
    DateTimeOffset UpdatedAt);

public sealed record BatchPreprocessResponse(
    IReadOnlyList<UploadQualityReportDto> Processed,
    int TotalRequested,
    int TotalSucceeded,
    int TotalFailed);
