using PaperRebuild.Application.DTOs;

namespace PaperRebuild.Application.Abstractions;

public sealed record AiMultiPageOcrLineHint(
    string Text,
    double Confidence,
    double YRatio);

public sealed record AiMultiPageFragmentPayload(
    string FragmentId,
    string FragmentCode,
    string? CurrentPageId,
    int? CurrentPageNumber,
    int Width,
    int Height,
    double AreaPx,
    IReadOnlyList<double> LabMean,
    IReadOnlyList<double> RgbHistogram24,
    IReadOnlyList<double> TextureHistogram8,
    double DominantOrientationDeg,
    double InkCoverageRatio,
    int HorizontalLineCount,
    int VerticalLineCount,
    double DiagramStrokeDensity,
    string OcrText,
    IReadOnlyList<AiMultiPageOcrLineHint> OcrLines);

public sealed record AiMultiPageConfigPayload(
    double MinAssignmentConfidence,
    double MinClusterSimilarity,
    int? TargetPageCount,
    bool AllowFrontBackDetection,
    bool SinglePageMode);

public sealed record AiMultiPageCommand(
    IReadOnlyList<AiMultiPageFragmentPayload> Fragments,
    AiMultiPageConfigPayload Config);

public sealed record AiMultiPageResultPayload(
    string AlgorithmVersion,
    IReadOnlyList<SuggestedPageClusterDto> Clusters,
    IReadOnlyList<FragmentPageAssignmentDto> Assignments,
    IReadOnlyList<FragmentPageAssignmentDto> UnassignedFragments,
    IReadOnlyList<DetectedHeaderFooterPatternDto> DetectedPatterns,
    IReadOnlyList<FrontBackLinkSuggestionDto> FrontBackLinks,
    MultiPageDiagnosticsDto Diagnostics,
    double ProcessingMs);

public interface IAiMultiPageClient
{
    Task<AiMultiPageResultPayload> AnalyzeAsync(
        AiMultiPageCommand command,
        CancellationToken cancellationToken);
}

public interface IMultiPageService
{
    Task<MultiPageIntelligenceDto> AnalyzeProjectAsync(
        Guid userId,
        Guid projectId,
        AnalyzeMultiPageRequest request,
        CancellationToken cancellationToken);

    Task<ApplyMultiPageGroupingResponse> ApplyGroupingAsync(
        Guid userId,
        Guid projectId,
        ApplyMultiPageGroupingRequest request,
        CancellationToken cancellationToken);
}
