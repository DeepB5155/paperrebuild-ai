using PaperRebuild.Application.DTOs;

namespace PaperRebuild.Application.Abstractions;

public sealed record AiPositionedFragmentOcrPayload(
    string FragmentId,
    string FragmentCode,
    double PoseX,
    double PoseY,
    double PoseRotationDeg,
    double PoseScale,
    int Width,
    int Height,
    string OcrText,
    IReadOnlyList<OcrTextBoxDto> OcrBoxes,
    IReadOnlyList<LineAnchorDto> LineAnchors,
    int HorizontalLineCount,
    int VerticalLineCount,
    double DiagramStrokeDensity);

public sealed record AiExtractPageIntelligenceCommand(
    string PageId,
    int PageNumber,
    IReadOnlyList<AiPositionedFragmentOcrPayload> Fragments,
    IReadOnlyDictionary<string, IReadOnlyList<string?>> PriorCorrections);

public sealed record AiPageOcrTextRegionPayload(
    string RegionId,
    string FragmentId,
    string FragmentCode,
    string PageId,
    int PageNumber,
    string OcrText,
    string DisplayText,
    double Confidence,
    double PageX,
    double PageY,
    double PageWidth,
    double PageHeight,
    bool IsUserCorrected,
    string? CorrectionNote,
    string SourceLayer,
    bool OriginalPixelsPreserved);

public sealed record AiPageDocumentIntelligenceResult(
    string AlgorithmVersion,
    string PageId,
    int PageNumber,
    IReadOnlyList<AiPageOcrTextRegionPayload> TextRegions,
    IReadOnlyList<ExtractedTableRecordDto> ExtractedTables,
    DocumentCategorizationSuggestionDto Categorization,
    string FullPageText,
    string OriginalPixelsNote,
    double ProcessingMs);

public sealed record AiSearchHitPayload(
    string HitId,
    string ProjectId,
    string PageId,
    int PageNumber,
    string RegionId,
    string FragmentId,
    string FragmentCode,
    string Snippet,
    string MatchedText,
    bool IsUserCorrected,
    string SourceLayer,
    double PageX,
    double PageY,
    double PageWidth,
    double PageHeight,
    double Score);

public sealed record AiProjectSearchResult(
    string AlgorithmVersion,
    string ProjectId,
    string Query,
    int TotalHits,
    IReadOnlyList<AiSearchHitPayload> Hits,
    double ProcessingMs);

public sealed record AiSearchRegionsCommand(
    string ProjectId,
    string Query,
    IReadOnlyList<AiPageOcrTextRegionPayload> Regions,
    int Limit);

public sealed record AiDocumentQaCommand(
    string ProjectId,
    string Question,
    IReadOnlyList<AiPageOcrTextRegionPayload> Regions,
    IReadOnlyList<ExtractedTableRecordDto> Tables);

public sealed record AiGroundedCitationPayload(
    string CitationId,
    string PageId,
    int PageNumber,
    string RegionId,
    string FragmentId,
    string FragmentCode,
    string QuotedText,
    double PageX,
    double PageY,
    double PageWidth,
    double PageHeight,
    double Confidence,
    bool IsUserCorrected);

public sealed record AiDocumentQaResult(
    string AlgorithmVersion,
    string ProjectId,
    string Question,
    string Answer,
    IReadOnlyList<string> SummaryLines,
    bool Grounded,
    bool NoUngroundedGeneration,
    string OcrVsPixelDisclaimer,
    IReadOnlyList<AiGroundedCitationPayload> Citations,
    double ProcessingMs);

public sealed record AiSearchablePdfPagePayload(
    string PageId,
    int PageNumber,
    string VersionId,
    string ImageStorageKey,
    IReadOnlyList<AiPageOcrTextRegionPayload> TextRegions);

public sealed record AiGenerateSearchablePdfCommand(
    string ProjectId,
    string ExportId,
    IReadOnlyList<AiSearchablePdfPagePayload> Pages,
    int Dpi);

public sealed record AiSearchablePdfResult(
    string AlgorithmVersion,
    string OutputStorageKey,
    string FileName,
    long FileSizeBytes,
    string FileSha256,
    int PageCount,
    int IndexedRegionCount,
    bool OriginalImageLayerPreserved,
    double ProcessingMs);

public interface IAiDocumentIntelligenceClient
{
    Task<AiPageDocumentIntelligenceResult> ExtractPageAsync(
        AiExtractPageIntelligenceCommand command,
        CancellationToken cancellationToken);

    Task<AiProjectSearchResult> SearchRegionsAsync(
        AiSearchRegionsCommand command,
        CancellationToken cancellationToken);

    Task<AiDocumentQaResult> AnswerQuestionAsync(
        AiDocumentQaCommand command,
        CancellationToken cancellationToken);

    Task<AiSearchablePdfResult> GenerateSearchablePdfAsync(
        AiGenerateSearchablePdfCommand command,
        CancellationToken cancellationToken);

    // Ollama (Option 2) disabled for now — uncomment to re-enable:
    /*
    Task<LocalLlmStatusResponse> GetLocalLlmStatusAsync(
        string? modelOverride,
        CancellationToken cancellationToken);

    Task<LocalTextRecoveryResponse> RecoverTextAsync(
        AiRecoverTextCommand command,
        CancellationToken cancellationToken);
    */
}

/*
public sealed record AiRecoverTextCommand(
    string ImageStorageKey,
    string OcrText,
    string? ModelOverride);
*/

public interface IDocumentIntelligenceService
{
    Task<PageDocumentIntelligenceDto> ExtractPageAsync(
        Guid userId,
        Guid projectId,
        Guid pageId,
        ExtractPageIntelligenceRequest request,
        CancellationToken cancellationToken);

    Task<PageDocumentIntelligenceDto> GetPageIntelligenceAsync(
        Guid userId,
        Guid projectId,
        Guid pageId,
        CancellationToken cancellationToken);

    Task<PageOcrTextRegionDto> CorrectTextRegionAsync(
        Guid userId,
        Guid projectId,
        Guid regionRecordId,
        CorrectTextRegionRequest request,
        CancellationToken cancellationToken);

    Task<ProjectSearchResponse> SearchProjectAsync(
        Guid userId,
        Guid projectId,
        string query,
        int limit,
        CancellationToken cancellationToken);

    Task<DocumentQaResponse> AskQuestionAsync(
        Guid userId,
        Guid projectId,
        AskProjectQuestionRequest request,
        CancellationToken cancellationToken);

    Task<SearchablePdfResponse> GenerateSearchablePdfAsync(
        Guid userId,
        Guid projectId,
        GenerateSearchablePdfRequest request,
        CancellationToken cancellationToken);

    // Ollama (Option 2) disabled for now — uncomment to re-enable:
    /*
    Task<LocalLlmStatusResponse> GetLocalLlmStatusAsync(
        string? modelOverride,
        CancellationToken cancellationToken);

    Task<LocalTextRecoveryResponse> RecoverPageTextAsync(
        Guid userId,
        Guid projectId,
        Guid pageId,
        RecoverTextRequest request,
        CancellationToken cancellationToken);
    */
}
