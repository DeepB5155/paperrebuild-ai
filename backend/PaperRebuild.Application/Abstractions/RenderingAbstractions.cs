using PaperRebuild.Application.DTOs;

namespace PaperRebuild.Application.Abstractions;

public sealed record AiRenderFragmentInputPayload(
    string FragmentId,
    string FragmentCode,
    string SourceUploadId,
    string SourceUploadChecksum,
    string ImageStorageKey,
    string? MaskStorageKey,
    double X,
    double Y,
    double Rotation,
    double Scale,
    double Confidence,
    bool IsLocked,
    bool IsVerified,
    string PlacementSource,
    string ComponentId,
    int Width,
    int Height,
    double? OcrOrientationDeg = null);

public sealed record AiRenderUnplacedInputPayload(
    string FragmentId,
    string FragmentCode,
    string Reason);

public sealed record AiRenderCanvasSpecPayload(
    double MinX,
    double MinY,
    double MaxX,
    double MaxY,
    double Width,
    double Height,
    int? TargetPageWidth,
    int? TargetPageHeight);

public sealed record AiRenderConfigPayload(
    int MaxRenderDimensionPx,
    string Interpolation,
    double OverlapErrorRatioThreshold,
    double LowConfidenceThreshold,
    bool SeamlessMode = false,
    int SeamRefinePx = 6,
    bool EqualizeExposure = true,
    double FeatherRadiusPx = 2.5,
    int BridgeMicroGapsPx = 6,
    bool CropToContent = false,
    bool AutoUpright = false,
    bool StitchComponents = false);

public sealed record AiRenderOriginalCommand(
    string ProjectId,
    string PageId,
    string VersionId,
    IReadOnlyList<AiRenderFragmentInputPayload> Placements,
    IReadOnlyList<AiRenderUnplacedInputPayload> UnplacedFragments,
    AiRenderCanvasSpecPayload Canvas,
    AiRenderConfigPayload Config);

public sealed record AiOriginalPixelRenderReportPayload(
    string RendererVersion,
    string CoordinateConvention,
    double RenderScale,
    int CanvasWidth,
    int CanvasHeight,
    string OutputSha256,
    string PreviewSha256,
    RenderValidationReportDto ValidationReport,
    IReadOnlyList<FragmentProvenanceRecordDto> FragmentProvenance,
    PixelProvenanceSummaryDto PixelProvenanceSummary,
    double ProcessingMs,
    string? SeamlessSha256 = null,
    IReadOnlyList<AssemblyStepFrameDto>? AssemblySteps = null);

public sealed record AiRenderOriginalResult(
    string OriginalOutputStorageKey,
    string PreviewOutputStorageKey,
    AiOriginalPixelRenderReportPayload Report,
    string? SeamlessOutputStorageKey = null);

public interface IAiRenderingClient
{
    Task<AiRenderOriginalResult> RenderOriginalAsync(
        AiRenderOriginalCommand command,
        CancellationToken cancellationToken);
}

public interface IOriginalRenderService
{
    Task<RenderedVersionResponse> RenderVersionAsync(
        Guid userId,
        Guid versionId,
        RenderOriginalRequest request,
        CancellationToken cancellationToken);

    Task<RenderOutputReportDto> GetValidationReportAsync(
        Guid userId,
        Guid versionId,
        CancellationToken cancellationToken);

    Task<(Stream Content, string ContentType, string FileName)> OpenOriginalImageStreamAsync(
        Guid userId,
        Guid versionId,
        CancellationToken cancellationToken);

    Task<(Stream Content, string ContentType, string FileName)> OpenPreviewImageStreamAsync(
        Guid userId,
        Guid versionId,
        CancellationToken cancellationToken);

    Task<(Stream Content, string ContentType, string FileName)> OpenSeamlessImageStreamAsync(
        Guid userId,
        Guid versionId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<AssemblyStepFrameDto>> GetAssemblyStepsAsync(
        Guid userId,
        Guid versionId,
        CancellationToken cancellationToken);

    Task<(Stream Content, string ContentType, string FileName)> OpenAssemblyStepImageStreamAsync(
        Guid userId,
        Guid versionId,
        int stepIndex,
        CancellationToken cancellationToken);
}
