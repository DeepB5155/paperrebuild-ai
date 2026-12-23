using PaperRebuild.Domain.Enums;

namespace PaperRebuild.Application.DTOs;

public sealed record SolverConfigDto(
    double MinAnchorScore = 0.50,
    double MinEdgeScore = 0.25,
    double MaxPairOverlapRatio = 0.14,
    double MaxCycleTranslationErrorPx = 28.0,
    double MaxCycleRotationErrorDeg = 10.0,
    double MaxPlacementOverlapRatio = 0.12,
    int RefineIterations = 12,
    bool AllowPartial = true,
    int MaxAlternativeLayouts = 3,
    double ComponentGapPx = 48.0,
    double CanvasMarginPx = 24.0,
    bool DeferAmbiguousOuterBridges = false,
    string Strategy = "auto",
    int BeamWidth = 0,
    bool EnableLocalRepair = true,
    int MaxSolveTimeMs = 3000);

public sealed record LockedPlacementAnchorRequest(
    Guid FragmentId,
    double X,
    double Y,
    double Rotation = 0.0,
    double Scale = 1.0,
    bool IsVerified = true);

public sealed record RunGlobalSolveRequest(
    Guid? MatchJobId = null,
    bool UseLockedAnchorsFromLatestVersion = true,
    IReadOnlyList<LockedPlacementAnchorRequest>? LockedAnchors = null,
    SolverConfigDto? Config = null,
    string? IdempotencyKey = null);

public sealed record ApplyAlternativeLayoutRequest(
    int LayoutIndex,
    string? Notes = null);

public sealed record PlacedFragmentPoseDto(
    Guid? PlacementId,
    Guid FragmentId,
    string FragmentCode,
    double X,
    double Y,
    double Rotation,
    double Scale,
    double Confidence,
    bool IsLocked,
    bool IsVerified,
    string PlacementSource,
    string ComponentId,
    bool NeedsReview,
    IReadOnlyList<string> ReviewReasons);

public sealed record UnplacedFragmentDto(
    Guid FragmentId,
    string FragmentCode,
    string Reason,
    double? BestCandidateScore,
    IReadOnlyList<string> CandidateMatchIds);

public sealed record ContradictionDto(
    string Kind,
    string Severity,
    IReadOnlyList<string> FragmentIds,
    IReadOnlyList<string> MatchIds,
    double? TranslationErrorPx,
    double? RotationErrorDeg,
    double? OverlapRatio,
    string ResolutionAction,
    string Details);

public sealed record ConnectedComponentDto(
    string ComponentId,
    IReadOnlyList<string> FragmentIds,
    IReadOnlyList<string> EdgeMatchIds,
    double MeanConfidence,
    IReadOnlyList<double> BoundingBox);

public sealed record CanvasBoundsDto(
    double MinX,
    double MinY,
    double MaxX,
    double MaxY,
    double Width,
    double Height,
    bool InferredFromPageSettings,
    int? TargetPageWidth,
    int? TargetPageHeight,
    bool ExceedsPageBounds);

public sealed record AlternativeLayoutSummaryDto(
    int LayoutIndex,
    int PlacedCount,
    int UnplacedCount,
    double GlobalScore,
    int ContradictionCount,
    string Reason,
    IReadOnlyList<PlacedFragmentPoseDto> Placements,
    IReadOnlyList<UnplacedFragmentDto> UnplacedFragments,
    CanvasBoundsDto CanvasBounds,
    double SemanticCompactnessScore = 0.0);

public sealed record AutoReconstructRequest(
    bool SeamlessBlend = true,
    bool CleanOutput = true,
    bool EqualizeExposure = true,
    bool ForceReprocess = false,
    string? IdempotencyKey = null);

public sealed record AutoReconstructStageSummaryDto(
    string Stage,
    string Status,
    string Details,
    double DurationMs);

public sealed record AutoReconstructResponse(
    Guid ProjectId,
    Guid PageId,
    ReconstructionVersionDetailDto FinalVersion,
    Guid SolvedVersionId,
    Guid RenderedVersionId,
    Guid EnhancedVersionId,
    int UploadsProcessed,
    int FragmentsCount,
    int CandidateMatchesCount,
    int PlacedCount,
    int UnplacedCount,
    bool SeamlessBlendApplied,
    bool CleanOutputApplied,
    IReadOnlyList<AutoReconstructStageSummaryDto> Stages,
    double TotalDurationMs);

public sealed record SolverDiagnosticsDto(
    int NodesTotal,
    int EdgesTotal,
    int AcceptedEdgesUsed,
    int RejectedEdgesIgnored,
    int PlacedCount,
    int UnplacedCount,
    int ComponentCount,
    int CycleContradictions,
    int OverlapConflicts,
    int LockedAnchorCount,
    double GlobalConsistencyScore,
    double MeanSeamResidualPx,
    bool RequiresManualReview,
    IReadOnlyList<string> Notes,
    string? StrategyUsed = null);

public sealed record ReconstructionVersionSummaryDto(
    Guid VersionId,
    Guid JobId,
    Guid PageId,
    int VersionNumber,
    string AlgorithmVersion,
    int PlacedCount,
    int UnplacedCount,
    int ComponentCount,
    int ContradictionCount,
    double GlobalConsistencyScore,
    bool RequiresManualReview,
    DateTimeOffset CreatedAt,
    bool HasOriginalOutput = false,
    bool HasEnhancedOutput = false,
    bool HasAiFillOutput = false);

public sealed record ReconstructionVersionDetailDto(
    Guid VersionId,
    Guid JobId,
    Guid PageId,
    int VersionNumber,
    string AlgorithmVersion,
    ReconstructionJobDto Job,
    CanvasBoundsDto CanvasBounds,
    SolverDiagnosticsDto Diagnostics,
    IReadOnlyList<PlacedFragmentPoseDto> Placements,
    IReadOnlyList<UnplacedFragmentDto> UnplacedFragments,
    IReadOnlyList<ConnectedComponentDto> Components,
    IReadOnlyList<ContradictionDto> Contradictions,
    IReadOnlyList<AlternativeLayoutSummaryDto> Alternatives,
    DateTimeOffset CreatedAt,
    RenderOutputReportDto? Render = null,
    EnhancementReportDto? Enhancement = null,
    RestorationDerivativeReportDto? Restoration = null);
