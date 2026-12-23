using PaperRebuild.Domain.Enums;

namespace PaperRebuild.Application.DTOs;

public sealed record AnalyzeMultiPageRequest(
    double MinAssignmentConfidence = 0.58,
    double MinClusterSimilarity = 0.52,
    int? TargetPageCount = null,
    bool AllowFrontBackDetection = true);

public sealed record MultiPageAssignmentClueDto(
    string Kind,
    double Weight,
    string Summary);

public sealed record FragmentPageAssignmentDto(
    string FragmentId,
    string FragmentCode,
    string? SuggestedClusterId,
    int? SuggestedPageIndex,
    Guid? SuggestedPageId,
    string Status,
    double Confidence,
    string? RunnerUpClusterId,
    double? RunnerUpConfidence,
    IReadOnlyList<MultiPageAssignmentClueDto> Clues,
    string? UncertaintyReason);

public sealed record DetectedHeaderFooterPatternDto(
    string Role,
    string NormalizedText,
    int OccurrenceCount,
    IReadOnlyList<string> ClusterIds,
    IReadOnlyList<string> FragmentIds,
    string LayoutSignature);

public sealed record FrontBackLinkSuggestionDto(
    string ClusterAId,
    string ClusterBId,
    string SuggestedFrontClusterId,
    string SuggestedBackClusterId,
    double Confidence,
    IReadOnlyList<string> Evidence);

public sealed record SuggestedPageClusterDto(
    string ClusterId,
    int SuggestedOrder,
    Guid? MappedPageId,
    int? PageNumberHint,
    string? ExtractedHeader,
    string? ExtractedFooter,
    string TemplateSignature,
    IReadOnlyList<string> FragmentIds,
    double MeanConfidence,
    double OrderingConfidence,
    IReadOnlyList<string> OrderingClues);

public sealed record MultiPageDiagnosticsDto(
    int TotalFragments,
    int AssignedCount,
    int UnassignedCount,
    int ClusterCount,
    int FrontBackPairsFound,
    int RepeatedPatternsFound,
    bool SinglePagePreserved,
    IReadOnlyList<string> Notes);

public sealed record MultiPageIntelligenceDto(
    string AlgorithmVersion,
    Guid ProjectId,
    PageMode PageMode,
    IReadOnlyList<SuggestedPageClusterDto> Clusters,
    IReadOnlyList<FragmentPageAssignmentDto> Assignments,
    IReadOnlyList<FragmentPageAssignmentDto> UnassignedFragments,
    IReadOnlyList<DetectedHeaderFooterPatternDto> DetectedPatterns,
    IReadOnlyList<FrontBackLinkSuggestionDto> FrontBackLinks,
    MultiPageDiagnosticsDto Diagnostics,
    IReadOnlyList<DocumentPageDto> ExistingPages,
    double ProcessingMs);

public sealed record FragmentPageOverrideItem(
    Guid FragmentId,
    Guid? TargetPageId);

public sealed record ApplyMultiPageGroupingRequest(
    IReadOnlyList<FragmentPageOverrideItem> Assignments,
    IReadOnlyList<Guid>? OrderedPageIds = null,
    bool CreateMissingPages = false);

public sealed record ApplyMultiPageGroupingResponse(
    Guid ProjectId,
    int ReassignedCount,
    int UnassignedKeptCount,
    IReadOnlyList<DocumentPageDto> UpdatedPages);
