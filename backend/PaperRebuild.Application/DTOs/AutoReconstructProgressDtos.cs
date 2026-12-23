namespace PaperRebuild.Application.DTOs;

public sealed record AutoReconstructProgressEvent(
    Guid RunId,
    Guid PageId,
    string Stage,
    string Status,
    int ProgressPercent,
    string Message,
    DateTimeOffset Timestamp,
    Guid? EnhancedVersionId = null,
    Guid? RenderedVersionId = null,
    int? FragmentsCount = null,
    int? PlacedCount = null,
    int? CandidateMatchesCount = null,
    IReadOnlyList<AssemblyStepFrameDto>? AssemblySteps = null);
