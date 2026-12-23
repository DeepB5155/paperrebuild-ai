using PaperRebuild.Application.Common;
using PaperRebuild.Domain.Enums;

namespace PaperRebuild.Application.DTOs;

public sealed record DetectFragmentsRequest(
    Guid? UploadId = null,
    string SegmentationMode = "automatic",
    bool RemoveBackground = true,
    bool DetectOverlappingPieces = true,
    int MinimumFragmentArea = 500,
    bool ReplaceExisting = true);

public sealed record FragmentBoundingBoxDto(
    int X,
    int Y,
    int Width,
    int Height);

public sealed record FragmentTransformDto(
    IReadOnlyList<IReadOnlyList<double>> SourceToFragmentMatrix,
    IReadOnlyList<IReadOnlyList<double>> FragmentToSourceMatrix);

public sealed record FragmentLineageDto(
    string Operation,
    IReadOnlyList<Guid> SourceFragmentIds,
    string? Note = null);

public sealed record FragmentDetailDto(
    Guid Id,
    Guid PageId,
    Guid UploadId,
    string FragmentCode,
    EdgeType EdgeType,
    FragmentDetectionStatus DetectionStatus,
    int SourceX,
    int SourceY,
    int SourceWidth,
    int SourceHeight,
    int Width,
    int Height,
    double AreaPx,
    double PerimeterPx,
    double? RotationHint,
    double? QualityScore,
    bool IsTouchingSplit,
    bool IsOverlappingSuspect,
    bool HasMask,
    string? AlgorithmVersion,
    IReadOnlyList<IReadOnlyList<double>> SourcePolygon,
    IReadOnlyList<IReadOnlyList<double>> LocalPolygon,
    FragmentTransformDto Transform,
    FragmentLineageDto? Lineage,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    bool HasFeatures = false,
    string? OcrPreview = null,
    double? OcrConfidence = null,
    double? FeatureQualityScore = null);

public sealed record UpdateFragmentRequest(
    EdgeType? EdgeType = null,
    FragmentDetectionStatus? DetectionStatus = null,
    double? RotationHint = null,
    IReadOnlyList<IReadOnlyList<double>>? Polygon = null);

public sealed record SplitFragmentRequest(
    IReadOnlyList<double> CutStart,
    IReadOnlyList<double> CutEnd,
    int MinimumFragmentArea = 200);

public sealed record MergeFragmentsRequest(
    IReadOnlyList<Guid> FragmentIds);

public sealed record FragmentListQuery(
    int Page = 1,
    int PageSize = 50,
    Guid? UploadId = null,
    EdgeType? EdgeType = null,
    FragmentDetectionStatus? DetectionStatus = null,
    double? MinQualityScore = null,
    SortDirection SortDirection = SortDirection.Asc);

public sealed record DetectFragmentsResponse(
    Guid PageId,
    IReadOnlyList<FragmentDetailDto> Fragments,
    int TotalDetected,
    int TotalUploadsProcessed);

public sealed record ConfirmFragmentsResponse(
    Guid PageId,
    int ConfirmedCount,
    PageStatus PageStatus);
