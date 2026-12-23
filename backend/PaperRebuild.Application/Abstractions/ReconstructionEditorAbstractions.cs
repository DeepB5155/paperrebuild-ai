using PaperRebuild.Application.DTOs;

namespace PaperRebuild.Application.Abstractions;

public interface IReconstructionEditorService
{
    Task<ReconstructionVersionDetailDto> SaveManualVersionAsync(
        Guid userId,
        Guid baseVersionId,
        SaveManualReconstructionRequest request,
        CancellationToken cancellationToken);

    Task<ReconstructionVersionDetailDto> RestoreVersionAsync(
        Guid userId,
        Guid sourceVersionId,
        RestoreVersionRequest request,
        CancellationToken cancellationToken);

    Task<ReconstructionVersionDiffDto> CompareVersionsAsync(
        Guid userId,
        Guid versionAId,
        Guid versionBId,
        CancellationToken cancellationToken);

    Task<ReconstructionVersionDetailDto> ReviewFragmentPlacementAsync(
        Guid userId,
        Guid versionId,
        Guid fragmentId,
        MarkPlacementReviewedRequest request,
        CancellationToken cancellationToken);
}
