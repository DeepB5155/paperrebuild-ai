using PaperRebuild.Application.Common;
using PaperRebuild.Domain.Enums;

namespace PaperRebuild.Application.DTOs;

public sealed record MatchingWeightsDto(
    double Geometry = 0.30,
    double Edge = 0.25,
    double Visual = 0.20,
    double Ocr = 0.15,
    double Color = 0.10,
    bool IsExperimental = true);

public sealed record RunMatchingRequest(
    int TopKPerFragment = 5,
    int MaxCandidatesTotal = 500,
    double MinEdgeLengthRatio = 0.55,
    double MinScoreThreshold = 0.20,
    bool AllowRotation = true,
    MatchingWeightsDto? Weights = null,
    string? IdempotencyKey = null);

public sealed record UpdateCandidateMatchStatusRequest(
    CandidateMatchStatus Status);

public sealed record PairwiseTransformDto(
    int EdgeAIndex,
    int EdgeBIndex,
    double RelativeRotationDeg,
    IReadOnlyList<double> TranslationXy,
    double Scale,
    IReadOnlyList<double> AnchorAXy,
    IReadOnlyList<double> AnchorBXy,
    double SeamLengthPx,
    double OverlapPenaltyRatio);

public sealed record ScoreBreakdownDto(
    double? GeometryScore,
    double? EdgeScore,
    double? VisualScore,
    double? OcrScore,
    double? ColorScore,
    IReadOnlyList<string> AvailableSignals,
    IReadOnlyList<string> UnavailableSignals,
    IReadOnlyDictionary<string, double> WeightsUsed,
    string WeightsExperimentalNote,
    double NormalizedTotal,
    string ConfidenceTier,
    IReadOnlyList<string> EvidenceNotes);

public sealed record CandidateMatchDto(
    Guid Id,
    Guid JobId,
    Guid FragmentAId,
    Guid FragmentBId,
    string FragmentACode,
    string FragmentBCode,
    int RankForA,
    string EdgeAClass,
    string EdgeBClass,
    double Score,
    CandidateMatchStatus Status,
    ScoreBreakdownDto ScoreBreakdown,
    PairwiseTransformDto Transform,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record RunMatchingResponse(
    ReconstructionJobDto Job,
    int PairsConsidered,
    int PairsFilteredOut,
    IReadOnlyList<CandidateMatchDto> Candidates);

public sealed record CandidateMatchListQuery(
    int Page = 1,
    int PageSize = 50,
    CandidateMatchStatus? Status = null,
    Guid? FragmentId = null,
    double? MinScore = null);
