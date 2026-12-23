using PaperRebuild.Domain.Enums;

namespace PaperRebuild.Application.DTOs;

public sealed record EnhancementSettingsDto(
    bool LightingNormalization = true,
    bool BackgroundCleanup = true,
    double DenoiseStrength = 0.35,
    double ContrastGain = 1.15,
    bool ColorNormalization = true,
    double SharpenAmount = 0.25,
    bool EnableAiFill = false,
    string AiFillLabelText = "AI-GENERATED FILL - NOT ORIGINAL PIXELS",
    bool CleanOutput = false,
    bool RestoreRuledLines = true,
    bool RestorePaperGrain = true);

public sealed record EnhanceVersionRequest(
    EnhancementSettingsDto? Settings = null,
    string? IdempotencyKey = null,
    bool UseSeamlessComposite = false);

public sealed record GeneratedRegionBoxDto(
    int X,
    int Y,
    int Width,
    int Height,
    int PixelCount);

public sealed record EnhancementReportDto(
    Guid? SourceVersionId,
    string EnhancementVersion,
    string OutputLabel,
    string EnhancedOutputStorageKey,
    string SourceOriginalSha256,
    string EnhancedSha256,
    bool AiFillEnabled,
    string? AiFillOutputLabel,
    string? AiFillOutputStorageKey,
    string? AiFillSha256,
    IReadOnlyList<GeneratedRegionBoxDto> GeneratedRegions,
    int GeneratedPixelCount,
    double GeneratedAreaRatio,
    EnhancementSettingsDto Settings,
    double ProcessingMs,
    int RuledLinesRestoredCount = 0);

public sealed record EnhancedVersionResponse(
    Guid SourceVersionId,
    ReconstructionVersionDetailDto EnhancedVersion,
    EnhancementReportDto Enhancement);

public sealed record ExportPageProvenanceDto(
    string PageId,
    int PageNumber,
    string VersionId,
    int VersionNumber,
    string OutputLabel,
    string SourceImageSha256,
    int RenderedWidth,
    int RenderedHeight);

public sealed record CreateExportRequest(
    ExportFormat Format,
    ExportOutputType OutputType = ExportOutputType.Original,
    IReadOnlyList<Guid>? PageVersionIds = null,
    string PageSize = "original",
    int Dpi = 150,
    int JpgQuality = 92,
    IReadOnlyList<int>? JpgBackgroundRgb = null,
    bool IncludeBoundaries = false,
    bool IncludeConfidence = false,
    bool IncludeGaps = false,
    string? IdempotencyKey = null);

public sealed record ExportedFileDetailDto(
    Guid Id,
    Guid ProjectId,
    Guid VersionId,
    Guid? JobId,
    ExportFormat Format,
    ExportOutputType OutputType,
    string OutputLabel,
    JobStatus Status,
    int ProgressPercent,
    string FileName,
    string ContentType,
    long FileSizeBytes,
    string? Sha256Hash,
    int PageCount,
    IReadOnlyList<ExportPageProvenanceDto> Pages,
    string? ErrorMessage,
    DateTimeOffset CreatedAt);
