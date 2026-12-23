namespace PaperRebuild.Application.DTOs;

public sealed record ScaleBenchmarkRowDto(
    int FragmentCount,
    double MatchingMs,
    double SolveMs,
    double TotalMs,
    double PeakMemoryMb,
    int PairsConsidered,
    int PairsFilteredOut,
    int CandidatesRetained,
    double TrueNeighborRecall,
    double PlacedRatio,
    double KabschRmsePx,
    double ThroughputFragsPerSec);

public sealed record GpuAccelerationEvaluationDto(
    IReadOnlyList<string> AvailableOnnxProviders,
    bool CudaAvailable,
    double CpuMatrixPrefilterMs1000,
    bool GpuRecommendedNow,
    string EngineeringDecision);

public sealed record Phase18StressReportDto(
    string AlgorithmVersion,
    IReadOnlyList<int> ScalesTested,
    IReadOnlyList<ScaleBenchmarkRowDto> Results,
    GpuAccelerationEvaluationDto GpuEvaluation,
    bool CheckpointResumabilityVerified,
    bool IncrementalReuseVerified,
    IReadOnlyList<string> Notes,
    double TotalBenchmarkMs);

public sealed record HierarchicalStageReportDto(
    bool HierarchicalStagingUsed,
    int Stage1ClusterCount,
    int Stage2BridgesUsed,
    bool IncrementalReuseUsed,
    int ReusedFragmentCount,
    int RecomputedFragmentCount,
    double SpatialIndexCellSizePx,
    double SolveMs);

public sealed record ReconstructLargeScaleRequest(
    bool EnableHierarchical = true,
    bool EnableIncrementalReuse = false,
    Guid? BaseVersionId = null,
    IReadOnlyList<Guid>? ChangedFragmentIds = null,
    double MinScoreThreshold = 0.25,
    int ClusterMaxSize = 48,
    int TopKPerFragment = 5,
    int MaxCandidatesTotal = 5000,
    bool AllowRotation = true,
    bool EnableCoarsePrefilter = true);

public sealed record LargeScalePageSolveResponse(
    string AlgorithmVersion,
    int FragmentCount,
    int PairsConsidered,
    int PairsFilteredOut,
    int CandidatesRetained,
    double MatchingMs,
    double PeakMemoryMb,
    HierarchicalStageReportDto HierarchicalReport,
    ReconstructionVersionDetailDto SolvedVersion);
