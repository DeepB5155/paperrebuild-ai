namespace PaperRebuild.Application.DTOs;

public sealed record EditablePlacementInput(
    Guid FragmentId,
    double X,
    double Y,
    double Rotation,
    double Scale = 1.0,
    bool IsLocked = false,
    bool IsVerified = false,
    string? PlacementSource = null);

public sealed record SaveManualReconstructionRequest(
    IReadOnlyList<EditablePlacementInput> Placements,
    int? ExpectedLatestVersionNumber = null,
    string? Notes = null,
    bool IsAutosave = false,
    string? IdempotencyKey = null);

public sealed record RestoreVersionRequest(
    int? ExpectedLatestVersionNumber = null,
    string? Notes = null);

public sealed record MarkPlacementReviewedRequest(
    bool IsVerified = true,
    bool? IsLocked = null,
    string? ReviewNotes = null,
    int? ExpectedLatestVersionNumber = null);

public sealed record PlacementDiffItemDto(
    Guid FragmentId,
    string FragmentCode,
    string ChangeType,
    double? OldX,
    double? OldY,
    double? OldRotation,
    bool? OldLocked,
    double? NewX,
    double? NewY,
    double? NewRotation,
    bool? NewLocked,
    string? PlacementSource);

public sealed record ReconstructionVersionDiffDto(
    Guid VersionAId,
    Guid VersionBId,
    int VersionANumber,
    int VersionBNumber,
    int AddedCount,
    int RemovedCount,
    int MovedCount,
    int LockChangedCount,
    IReadOnlyList<PlacementDiffItemDto> Diffs);
