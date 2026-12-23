using PaperRebuild.Application.DTOs;

namespace PaperRebuild.Application.Abstractions;

public sealed record AiScaleIncrementalDeltaPayload(
    IReadOnlyList<AiPlacedFragmentPoseResult> PriorPlacements,
    IReadOnlyList<string> ChangedFragmentIds);

public sealed record AiScaleSolveCommand(
    IReadOnlyList<AiMatchingFragmentInput> Fragments,
    IReadOnlyList<AiSolverFragmentNodePayload> Nodes,
    IReadOnlyList<AiSolverCandidateEdgePayload> ExistingEdges,
    IReadOnlyList<AiSolverLockedAnchorPayload> LockedAnchors,
    AiPageDimensionHintPayload? PageHint,
    object MatchingConfig,
    object SolverConfig,
    object HierarchicalConfig,
    AiScaleIncrementalDeltaPayload? IncrementalDelta);

public sealed record AiScaleSolveResult(
    string AlgorithmVersion,
    int FragmentCount,
    int PairsConsidered,
    int PairsFilteredOut,
    int CandidatesRetained,
    double MatchingMs,
    AiGlobalSolveResult SolveResult,
    HierarchicalStageReportDto HierarchicalReport,
    double PeakMemoryMb);

public interface IAiScaleClient
{
    Task<AiScaleSolveResult> MatchAndSolveAsync(
        AiScaleSolveCommand command,
        CancellationToken cancellationToken);

    Task<Phase18StressReportDto> GetStressReportAsync(
        string scalesCsv,
        CancellationToken cancellationToken);
}

public interface IScaleOperationsService
{
    Task<LargeScalePageSolveResponse> ReconstructLargeScaleAsync(
        Guid userId,
        Guid projectId,
        Guid pageId,
        ReconstructLargeScaleRequest request,
        CancellationToken cancellationToken);

    Task<Phase18StressReportDto> GetStressBenchmarkReportAsync(
        string scalesCsv,
        CancellationToken cancellationToken);
}
