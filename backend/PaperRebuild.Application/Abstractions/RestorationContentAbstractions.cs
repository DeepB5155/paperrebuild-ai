using PaperRebuild.Application.DTOs;

namespace PaperRebuild.Application.Abstractions;

public sealed record AiAnalyzeContentFragmentItem(
    string FragmentId,
    string FragmentCode,
    string? ImageStorageKey,
    string? MaskStorageKey,
    int Width,
    int Height,
    object Visual,
    object Geometry,
    object? Ocr);

public sealed record AiAnalyzeContentCommand(
    IReadOnlyList<AiAnalyzeContentFragmentItem> Fragments,
    bool ScanDegradedRegions);

public sealed record AiAnalyzeContentResult(
    string AlgorithmVersion,
    DocumentTypeSuggestionDto DocumentTypeSuggestion,
    TableStructureAnalysisDto TableStructure,
    DiagramContinuityAnalysisDto DiagramContinuity,
    IReadOnlyList<DegradedRegionBoxDto> DegradedRegions,
    bool ReviewRecommended,
    IReadOnlyDictionary<string, int> OcrScriptSummary,
    double ProcessingMs);

public sealed record AiApplyRestorationCommand(
    string ProjectId,
    string PageId,
    string SourceVersionId,
    string TargetVersionId,
    string OriginalOutputStorageKey,
    RestorationSettingsDto Settings);

public sealed record AiApplyRestorationResult(
    string RestorationOutputStorageKey,
    string RestorationMaskStorageKey,
    RestorationDerivativeReportDto Report);

public interface IAiRestorationContentClient
{
    Task<AiAnalyzeContentResult> AnalyzeContentAsync(
        AiAnalyzeContentCommand command,
        CancellationToken cancellationToken);

    Task<AiApplyRestorationResult> ApplyRestorationAsync(
        AiApplyRestorationCommand command,
        CancellationToken cancellationToken);

    Task<OcrLanguageEvaluationReportDto> GetOcrLanguageEvaluationAsync(
        CancellationToken cancellationToken);
}

public interface IRestorationContentService
{
    Task<ContentIntelligenceDto> AnalyzePageContentAsync(
        Guid userId,
        Guid projectId,
        Guid pageId,
        AnalyzePageContentRequest request,
        CancellationToken cancellationToken);

    Task<RestoredVersionResponse> ApplyOptInRestorationAsync(
        Guid userId,
        Guid versionId,
        ApplyRestorationRequest request,
        CancellationToken cancellationToken);

    Task<(Stream Content, string ContentType, string FileName)> OpenRestorationImageStreamAsync(
        Guid userId,
        Guid versionId,
        CancellationToken cancellationToken);

    Task<(Stream Content, string ContentType, string FileName)> OpenRestorationMaskStreamAsync(
        Guid userId,
        Guid versionId,
        CancellationToken cancellationToken);

    Task<OcrLanguageEvaluationReportDto> GetOcrLanguageEvaluationAsync(
        CancellationToken cancellationToken);
}
