using PaperRebuild.Application.DTOs;

namespace PaperRebuild.Application.Abstractions;

public sealed record AiSolverFragmentNodePayload(
    string FragmentId,
    string FragmentCode,
    int Width,
    int Height,
    double AreaPx,
    IReadOnlyList<IReadOnlyList<double>> BoundaryPolygon,
    bool IsVerified);

public sealed record AiSolverCandidateEdgePayload(
    string MatchId,
    string FragmentAId,
    string FragmentBId,
    double Score,
    string Status,
    string ConfidenceTier,
    double RelativeRotationDeg,
    IReadOnlyList<double> TranslationXy,
    IReadOnlyList<double> AnchorAXy,
    IReadOnlyList<double> AnchorBXy,
    double SeamLengthPx,
    double OverlapPenaltyRatio,
    bool IsAmbiguousOuter = false);

public sealed record AiSolverLockedAnchorPayload(
    string FragmentId,
    double X,
    double Y,
    double Rotation,
    double Scale,
    bool IsVerified);

public sealed record AiPageDimensionHintPayload(
    string? PageSize,
    int? Width,
    int? Height);

public sealed record AiSolveLayoutCommand(
    IReadOnlyList<AiSolverFragmentNodePayload> Fragments,
    IReadOnlyList<AiSolverCandidateEdgePayload> Edges,
    IReadOnlyList<AiSolverLockedAnchorPayload> LockedAnchors,
    AiPageDimensionHintPayload? PageHint,
    SolverConfigDto Config);

public sealed record AiPlacedFragmentPoseResult(
    string FragmentId,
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

public sealed record AiUnplacedFragmentResult(
    string FragmentId,
    string FragmentCode,
    string Reason,
    double? BestCandidateScore,
    IReadOnlyList<string> CandidateMatchIds);

public sealed record AiAlternativeLayoutResult(
    int LayoutIndex,
    int PlacedCount,
    int UnplacedCount,
    double GlobalScore,
    int ContradictionCount,
    string Reason,
    IReadOnlyList<AiPlacedFragmentPoseResult> Placements,
    IReadOnlyList<AiUnplacedFragmentResult> UnplacedFragments,
    CanvasBoundsDto CanvasBounds,
    double SemanticCompactnessScore = 0.0);

public sealed record AiGlobalSolveResult(
    string AlgorithmVersion,
    IReadOnlyList<AiPlacedFragmentPoseResult> Placements,
    IReadOnlyList<AiUnplacedFragmentResult> UnplacedFragments,
    IReadOnlyList<ConnectedComponentDto> Components,
    IReadOnlyList<ContradictionDto> Contradictions,
    IReadOnlyList<AiAlternativeLayoutResult> Alternatives,
    CanvasBoundsDto CanvasBounds,
    SolverDiagnosticsDto Diagnostics,
    double ProcessingMs);

public interface IAiReconstructionClient
{
    Task<AiGlobalSolveResult> SolveLayoutAsync(
        AiSolveLayoutCommand command,
        CancellationToken cancellationToken);
}

public interface IReconstructionSolverService
{
    Task<ReconstructionVersionDetailDto> SolvePageAsync(
        Guid userId,
        Guid pageId,
        RunGlobalSolveRequest request,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<ReconstructionVersionSummaryDto>> ListPageVersionsAsync(
        Guid userId,
        Guid pageId,
        CancellationToken cancellationToken);

    Task<ReconstructionVersionDetailDto> GetVersionDetailAsync(
        Guid userId,
        Guid versionId,
        CancellationToken cancellationToken);

    Task<ReconstructionVersionDetailDto> ApplyAlternativeLayoutAsync(
        Guid userId,
        Guid versionId,
        ApplyAlternativeLayoutRequest request,
        CancellationToken cancellationToken);
}

public interface IAutoReconstructService
{
    Task<AutoReconstructResponse> RunAsync(
        Guid userId,
        Guid pageId,
        AutoReconstructRequest request,
        CancellationToken cancellationToken);
}
