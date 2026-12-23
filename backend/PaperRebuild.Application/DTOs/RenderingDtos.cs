namespace PaperRebuild.Application.DTOs;

public sealed record RenderOriginalRequest(
    int MaxRenderDimensionPx = 4096,
    string Interpolation = "nearest",
    double OverlapErrorRatioThreshold = 0.05,
    double LowConfidenceThreshold = 0.65,
    string? IdempotencyKey = null,
    bool SeamlessMode = false,
    int SeamRefinePx = 6,
    bool EqualizeExposure = true,
    double FeatherRadiusPx = 2.5,
    int BridgeMicroGapsPx = 6,
    bool CropToContent = false,
    bool AutoUpright = false,
    bool StitchComponents = false);

public sealed record FragmentProvenanceRecordDto(
    string FragmentId,
    string FragmentCode,
    string SourceUploadId,
    string SourceUploadChecksum,
    string ImageStorageKey,
    string? MaskStorageKey,
    double PlacedX,
    double PlacedY,
    double Rotation,
    double Scale,
    IReadOnlyList<IReadOnlyList<double>> AffineMatrix2x3,
    int ForegroundPixels,
    int CompositedPixels,
    int OverlappedPixels,
    int OutOfBoundsPixels,
    IReadOnlyList<int> VisibleBbox);

public sealed record OverlapConflictItemDto(
    string FragmentAId,
    string FragmentBId,
    string FragmentACode,
    string FragmentBCode,
    int OverlapPixels,
    double OverlapRatio);

public sealed record ValidationCheckItemDto(
    string CheckName,
    bool Passed,
    string Severity,
    int Count,
    string Details);

public sealed record RenderValidationReportDto(
    bool IsValid,
    bool HasDuplicates,
    IReadOnlyList<string> DuplicateFragmentIds,
    int OverlapPixelCount,
    double OverlapAreaRatio,
    IReadOnlyList<OverlapConflictItemDto> OverlapConflicts,
    IReadOnlyList<string> OutOfBoundsFragmentIds,
    int OutOfBoundsPixelCount,
    int DisconnectedComponentCount,
    int UnplacedFragmentCount,
    IReadOnlyList<string> LowConfidenceFragmentIds,
    int VisibleFragmentPixels,
    int MissingGapPixels,
    double MissingGapRatio,
    IReadOnlyList<ValidationCheckItemDto> Checks);

public sealed record PixelProvenanceSummaryDto(
    int TotalVisiblePixels,
    int TraceablePixels,
    int UntraceablePixels,
    IReadOnlyList<string> UniqueSourceUploads,
    IReadOnlyList<string> UniqueSourceChecksums,
    string Interpolation);

public sealed record AssemblyStepFrameDto(
    int StepIndex,
    string Stage,
    string Title,
    string Description,
    string ImageStorageKey,
    IReadOnlyDictionary<string, double> Metrics);

public sealed record RenderOutputReportDto(
    Guid? SourceVersionId,
    string RendererVersion,
    string CoordinateConvention,
    double RenderScale,
    int CanvasWidth,
    int CanvasHeight,
    string OriginalOutputStorageKey,
    string PreviewOutputStorageKey,
    string OutputSha256,
    string PreviewSha256,
    RenderValidationReportDto ValidationReport,
    IReadOnlyList<FragmentProvenanceRecordDto> FragmentProvenance,
    PixelProvenanceSummaryDto PixelProvenanceSummary,
    double ProcessingMs,
    string? SeamlessOutputStorageKey = null,
    string? SeamlessSha256 = null,
    IReadOnlyList<AssemblyStepFrameDto>? AssemblySteps = null);

public sealed record RenderedVersionResponse(
    Guid SourceVersionId,
    ReconstructionVersionDetailDto RenderedVersion,
    RenderOutputReportDto Render);
