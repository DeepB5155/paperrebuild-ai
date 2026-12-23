using PaperRebuild.Application.Common;
using PaperRebuild.Application.DTOs;

namespace PaperRebuild.Application.Abstractions;

public sealed record AiSegmentationConfigPayload(
    string UploadType,
    string SegmentationMode,
    bool RemoveBackground,
    bool DetectOverlappingPieces,
    int MinimumFragmentArea);

public sealed record AiDetectFragmentsCommand(
    Guid UploadId,
    Guid ProjectId,
    Guid PageId,
    string WorkingStorageKey,
    AiSegmentationConfigPayload Config);

public sealed record AiExtractPolygonCommand(
    Guid UploadId,
    Guid ProjectId,
    Guid PageId,
    string WorkingStorageKey,
    IReadOnlyList<IReadOnlyList<double>> Polygon);

public sealed record AiSplitFragmentCommand(
    Guid UploadId,
    Guid ProjectId,
    Guid PageId,
    string WorkingStorageKey,
    IReadOnlyList<IReadOnlyList<double>> Polygon,
    IReadOnlyList<double> CutStart,
    IReadOnlyList<double> CutEnd,
    int MinimumFragmentArea);

public sealed record AiMergeFragmentsCommand(
    Guid UploadId,
    Guid ProjectId,
    Guid PageId,
    string WorkingStorageKey,
    IReadOnlyList<IReadOnlyList<IReadOnlyList<double>>> Polygons);

public sealed record AiFragmentMetadataPayload(
    int Index,
    FragmentBoundingBoxDto BoundingBox,
    IReadOnlyList<IReadOnlyList<double>> SourcePolygon,
    IReadOnlyList<IReadOnlyList<double>> LocalPolygon,
    IReadOnlyList<IReadOnlyList<double>> SourceToFragmentMatrix,
    IReadOnlyList<IReadOnlyList<double>> FragmentToSourceMatrix,
    int CropWidth,
    int CropHeight,
    double AreaPx,
    double PerimeterPx,
    string EdgeType,
    double RotationHint,
    double QualityScore,
    bool IsTouchingSplit,
    bool IsOverlappingSuspect);

public sealed record AiStoredFragmentArtifact(
    string ArtifactId,
    string ImageStorageKey,
    string MaskStorageKey,
    AiFragmentMetadataPayload Metadata);

public sealed record AiDetectFragmentsResult(
    string AlgorithmVersion,
    int WorkingWidth,
    int WorkingHeight,
    string BackgroundType,
    string OverlayStorageKey,
    IReadOnlyList<AiStoredFragmentArtifact> Fragments,
    double ProcessingMs);

public interface IAiSegmentationClient
{
    Task<AiDetectFragmentsResult> DetectAsync(AiDetectFragmentsCommand command, CancellationToken cancellationToken);
    Task<AiStoredFragmentArtifact> ExtractPolygonAsync(AiExtractPolygonCommand command, CancellationToken cancellationToken);
    Task<IReadOnlyList<AiStoredFragmentArtifact>> SplitAsync(AiSplitFragmentCommand command, CancellationToken cancellationToken);
    Task<AiStoredFragmentArtifact> MergeAsync(AiMergeFragmentsCommand command, CancellationToken cancellationToken);
}

public interface IFragmentService
{
    Task<DetectFragmentsResponse> DetectForPageAsync(
        Guid userId,
        Guid pageId,
        DetectFragmentsRequest request,
        CancellationToken cancellationToken);

    Task<DetectFragmentsResponse> DetectForUploadAsync(
        Guid userId,
        Guid uploadId,
        Guid? targetPageId,
        DetectFragmentsRequest request,
        CancellationToken cancellationToken);

    Task<PagedResult<FragmentDetailDto>> ListByPageAsync(
        Guid userId,
        Guid pageId,
        FragmentListQuery query,
        CancellationToken cancellationToken);

    Task<FragmentDetailDto> GetByIdAsync(Guid userId, Guid fragmentId, CancellationToken cancellationToken);

    Task<FragmentDetailDto> UpdateAsync(
        Guid userId,
        Guid fragmentId,
        UpdateFragmentRequest request,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<FragmentDetailDto>> SplitAsync(
        Guid userId,
        Guid fragmentId,
        SplitFragmentRequest request,
        CancellationToken cancellationToken);

    Task<FragmentDetailDto> MergeAsync(
        Guid userId,
        Guid pageId,
        MergeFragmentsRequest request,
        CancellationToken cancellationToken);

    Task<ConfirmFragmentsResponse> ConfirmPageFragmentsAsync(
        Guid userId,
        Guid pageId,
        CancellationToken cancellationToken);

    Task DeleteAsync(Guid userId, Guid fragmentId, CancellationToken cancellationToken);

    Task<(Stream Content, string ContentType, string FileName)> OpenAssetStreamAsync(
        Guid userId,
        Guid fragmentId,
        string assetKind,
        CancellationToken cancellationToken);

    Task<(Stream Content, string ContentType, string FileName)> OpenUploadOverlayStreamAsync(
        Guid userId,
        Guid uploadId,
        CancellationToken cancellationToken);
}
