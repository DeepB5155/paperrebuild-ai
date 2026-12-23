using System.Text.Json;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Entities;

namespace PaperRebuild.Infrastructure.Reconstruction;

internal sealed record StoredPlacementMeta(
    string ComponentId,
    bool NeedsReview,
    IReadOnlyList<string> ReviewReasons);

internal sealed record StoredVersionMetadata(
    string AlgorithmVersion,
    Guid? SourceMatchJobId,
    CanvasBoundsDto CanvasBounds,
    SolverDiagnosticsDto Diagnostics,
    IReadOnlyDictionary<Guid, StoredPlacementMeta> PlacementMeta,
    IReadOnlyList<UnplacedFragmentDto> UnplacedFragments,
    IReadOnlyList<ConnectedComponentDto> Components,
    IReadOnlyList<ContradictionDto> Contradictions,
    IReadOnlyList<AlternativeLayoutSummaryDto> Alternatives,
    double ProcessingMs,
    RenderOutputReportDto? RenderReport = null,
    EnhancementReportDto? EnhancementReport = null,
    RestorationDerivativeReportDto? RestorationReport = null);

internal static class ReconstructionVersionMapper
{
    public static readonly JsonSerializerOptions CamelJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static ReconstructionJobDto MapJobToDto(ReconstructionJob job) =>
        new(
            job.Id,
            job.PageId,
            job.JobType,
            job.Status,
            job.ProgressPercent,
            job.CurrentStage,
            job.AlgorithmVersion,
            job.RetryCount,
            job.ErrorCode,
            job.ErrorMessage,
            job.StartedAt,
            job.CompletedAt,
            job.CreatedAt);
}
