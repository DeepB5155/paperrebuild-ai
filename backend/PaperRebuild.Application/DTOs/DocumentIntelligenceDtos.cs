namespace PaperRebuild.Application.DTOs;

public sealed record ExtractPageIntelligenceRequest(
    Guid? VersionId = null,
    bool ForceFeatureExtraction = false);

public sealed record CorrectTextRegionRequest(
    string CorrectedText,
    string? CorrectionNote = null);

public sealed record AskProjectQuestionRequest(
    string Question,
    IReadOnlyList<Guid>? PageIds = null);

public sealed record GenerateSearchablePdfRequest(
    IReadOnlyList<Guid>? PageIds = null,
    int Dpi = 150);

public sealed record PageOcrTextRegionDto(
    Guid Id,
    string RegionId,
    Guid FragmentId,
    string FragmentCode,
    Guid PageId,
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
    DateTimeOffset? CorrectedAt,
    string SourceLayer,
    bool OriginalPixelsPreserved);

public sealed record ExtractedTableCellDto(
    int RowIndex,
    int ColIndex,
    string Text,
    double Confidence,
    double PageX,
    double PageY,
    double PageWidth,
    double PageHeight,
    string SourceFragmentId,
    string SourceFragmentCode);

public sealed record ExtractedTableRecordDto(
    string TableId,
    string PageId,
    int PageNumber,
    int RowCount,
    int ColCount,
    double Confidence,
    double PageX,
    double PageY,
    double PageWidth,
    double PageHeight,
    IReadOnlyList<ExtractedTableCellDto> Cells,
    string CsvPreview,
    IReadOnlyList<string> ProvenanceFragmentIds);

public sealed record DocumentCategorizationSuggestionDto(
    string Category,
    double Confidence,
    bool IsAdvisoryOnly,
    IReadOnlyList<string> KeywordsMatched,
    string Explanation);

public sealed record PageDocumentIntelligenceDto(
    Guid IntelligenceId,
    string AlgorithmVersion,
    Guid ProjectId,
    Guid PageId,
    int PageNumber,
    Guid? VersionId,
    IReadOnlyList<PageOcrTextRegionDto> TextRegions,
    IReadOnlyList<ExtractedTableRecordDto> ExtractedTables,
    DocumentCategorizationSuggestionDto Categorization,
    string FullPageText,
    string OriginalPixelsNote,
    double ProcessingMs,
    DateTimeOffset UpdatedAt);

public sealed record ProjectSearchHitDto(
    string HitId,
    Guid ProjectId,
    Guid PageId,
    int PageNumber,
    Guid RegionRecordId,
    string RegionId,
    Guid FragmentId,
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

public sealed record ProjectSearchResponse(
    string AlgorithmVersion,
    Guid ProjectId,
    string Query,
    int TotalHits,
    IReadOnlyList<ProjectSearchHitDto> Hits,
    double ProcessingMs);

public sealed record GroundedCitationDto(
    string CitationId,
    Guid PageId,
    int PageNumber,
    string RegionId,
    Guid FragmentId,
    string FragmentCode,
    string QuotedText,
    double PageX,
    double PageY,
    double PageWidth,
    double PageHeight,
    double Confidence,
    bool IsUserCorrected);

public sealed record DocumentQaResponse(
    string AlgorithmVersion,
    Guid ProjectId,
    string Question,
    string Answer,
    IReadOnlyList<string> SummaryLines,
    bool Grounded,
    bool NoUngroundedGeneration,
    string OcrVsPixelDisclaimer,
    IReadOnlyList<GroundedCitationDto> Citations,
    double ProcessingMs);

public sealed record SearchablePdfResponse(
    Guid ExportId,
    Guid ProjectId,
    Guid VersionId,
    string FileName,
    string ContentType,
    long FileSizeBytes,
    string? Sha256Hash,
    int PageCount,
    int IndexedRegionCount,
    bool OriginalImageLayerPreserved,
    double ProcessingMs,
    DateTimeOffset CreatedAt);

// Ollama (Option 2) DTOs disabled for now — uncomment to re-enable local offline text recovery:
/*
public sealed record LocalLlmStatusResponse(
    bool Available,
    bool ModelReady,
    string BaseUrl,
    string ConfiguredModel,
    IReadOnlyList<string> InstalledModels,
    string SetupHint);

public sealed record RecoverTextRequest(
    Guid? VersionId = null,
    string? ModelOverride = null);

public sealed record TextRecoveryChangeDto(
    string OriginalSnippet,
    string SuggestedText,
    string Reason,
    string Confidence);

public sealed record LocalTextRecoveryResponse(
    bool Available,
    string ModelUsed,
    string OriginalOcrText,
    string RecoveredText,
    IReadOnlyList<TextRecoveryChangeDto> Changes,
    string Disclaimer,
    bool OriginalPixelsModified,
    string? ErrorMessage,
    double ProcessingMs);
*/
