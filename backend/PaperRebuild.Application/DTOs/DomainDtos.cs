using PaperRebuild.Domain.Enums;

namespace PaperRebuild.Application.DTOs;

public sealed record UserDto(
    Guid Id,
    string Email,
    string? DisplayName,
    bool IsActive,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string PlatformRole = "User");

public sealed record ProjectDto(
    Guid Id,
    Guid UserId,
    string Name,
    string? Description,
    InputMode InputMode,
    OutputMode OutputMode,
    PageMode PageMode,
    CutType CutType,
    string? DefaultPageSize,
    ProjectStatus Status,
    bool IsArchived,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record DocumentPageDto(
    Guid Id,
    Guid ProjectId,
    int PageNumber,
    string? PageSize,
    int? Width,
    int? Height,
    PageStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record UploadDto(
    Guid Id,
    Guid ProjectId,
    Guid? PageId,
    string OriginalFilename,
    string ContentType,
    long FileSize,
    string Sha256Hash,
    UploadType UploadType,
    int? Width,
    int? Height,
    int? ExifOrientation,
    int VersionNumber,
    Guid? ReplacedByUploadId,
    bool HasWorkingCopy,
    DateTimeOffset CreatedAt,
    QualityStatus? QualityStatus = null,
    double? QualityScore = null,
    bool HasPreprocessingResult = false,
    int WarningCount = 0);

public sealed record FragmentDto(
    Guid Id,
    Guid PageId,
    Guid UploadId,
    string FragmentCode,
    EdgeType EdgeType,
    int? Width,
    int? Height,
    double? RotationHint,
    double? QualityScore,
    FragmentDetectionStatus DetectionStatus,
    DateTimeOffset CreatedAt);

public sealed record FragmentFeatureDto(
    Guid Id,
    Guid FragmentId,
    string? OcrText,
    string FeatureVersion,
    DateTimeOffset CreatedAt);

public sealed record ReconstructionJobDto(
    Guid Id,
    Guid PageId,
    string JobType,
    JobStatus Status,
    short ProgressPercent,
    string? CurrentStage,
    string? AlgorithmVersion,
    int RetryCount,
    string? ErrorCode,
    string? ErrorMessage,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset CreatedAt);

public sealed record ReconstructionVersionDto(
    Guid Id,
    Guid JobId,
    int VersionNumber,
    string MetadataJson,
    DateTimeOffset CreatedAt,
    Guid? CreatedByUserId);

public sealed record FragmentPlacementDto(
    Guid Id,
    Guid VersionId,
    Guid FragmentId,
    double X,
    double Y,
    double Rotation,
    double Scale,
    double? Confidence,
    bool IsLocked,
    bool IsVerified,
    PlacementSource PlacementSource,
    DateTimeOffset CreatedAt);

public sealed record ExportedFileDto(
    Guid Id,
    Guid ProjectId,
    Guid VersionId,
    ExportFormat Format,
    ExportOutputType OutputType,
    DateTimeOffset CreatedAt);

public sealed record AuditEventDto(
    Guid Id,
    Guid? UserId,
    Guid? ProjectId,
    string Action,
    string EntityType,
    Guid? EntityId,
    string MetadataJson,
    string? CorrelationId,
    DateTimeOffset CreatedAt);
