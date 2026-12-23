using PaperRebuild.Application.Common;
using PaperRebuild.Application.DTOs;

namespace PaperRebuild.Application.Abstractions;

public sealed record AiMatchingFragmentInput(
    string FragmentId,
    string FragmentCode,
    string EdgeType,
    IReadOnlyList<IReadOnlyList<double>> BoundaryPolygon,
    GeometryFeaturesDto Geometry,
    EdgeFeaturesDto Edges,
    VisualFeaturesDto Visual,
    OcrResultDto? Ocr);

public sealed record AiMatchingConfigPayload(
    int TopKPerFragment,
    int MaxCandidatesTotal,
    double MinEdgeLengthRatio,
    double MinScoreThreshold,
    bool AllowRotation,
    MatchingWeightsDto Weights);

public sealed record AiRunMatchingCommand(
    IReadOnlyList<AiMatchingFragmentInput> Fragments,
    AiMatchingConfigPayload Config);

public sealed record AiCandidateMatchItem(
    string FragmentAId,
    string FragmentBId,
    string FragmentACode,
    string FragmentBCode,
    int RankForA,
    string EdgeAClass,
    string EdgeBClass,
    double Score,
    ScoreBreakdownDto ScoreBreakdown,
    PairwiseTransformDto Transform);

public sealed record AiRunMatchingResult(
    string AlgorithmVersion,
    int FragmentCount,
    int PairsConsidered,
    int PairsFilteredOut,
    IReadOnlyList<AiCandidateMatchItem> Candidates,
    double ProcessingMs);

public interface IAiMatchingClient
{
    Task<AiRunMatchingResult> RunMatchingAsync(
        AiRunMatchingCommand command,
        CancellationToken cancellationToken);
}

public interface IMatchingService
{
    Task<RunMatchingResponse> RunForPageAsync(
        Guid userId,
        Guid pageId,
        RunMatchingRequest request,
        CancellationToken cancellationToken);

    Task<PagedResult<CandidateMatchDto>> ListByJobAsync(
        Guid userId,
        Guid jobId,
        CandidateMatchListQuery query,
        CancellationToken cancellationToken);

    Task<PagedResult<CandidateMatchDto>> ListLatestByPageAsync(
        Guid userId,
        Guid pageId,
        CandidateMatchListQuery query,
        CancellationToken cancellationToken);

    Task<CandidateMatchDto> UpdateStatusAsync(
        Guid userId,
        Guid matchId,
        UpdateCandidateMatchStatusRequest request,
        CancellationToken cancellationToken);
}
