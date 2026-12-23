using PaperRebuild.Application.DTOs;

namespace PaperRebuild.Application.Abstractions;

public sealed record AiEnhanceVersionCommand(
    string ProjectId,
    string PageId,
    string SourceVersionId,
    string TargetVersionId,
    string OriginalOutputStorageKey,
    EnhancementSettingsDto Settings,
    string? SourceCompositeStorageKey = null);

public sealed record AiEnhancementReportPayload(
    string EnhancementVersion,
    string OutputLabel,
    string SourceVersionId,
    string SourceOriginalSha256,
    string EnhancedSha256,
    bool AiFillEnabled,
    string? AiFillOutputLabel,
    string? AiFillSha256,
    IReadOnlyList<GeneratedRegionBoxDto> GeneratedRegions,
    int GeneratedPixelCount,
    double GeneratedAreaRatio,
    EnhancementSettingsDto Settings,
    double ProcessingMs,
    int RuledLinesRestoredCount = 0);

public sealed record AiEnhanceVersionResult(
    string EnhancedOutputStorageKey,
    string? AiFillOutputStorageKey,
    AiEnhancementReportPayload Report);

public sealed record AiFragmentOverlayBoxPayload(
    string FragmentCode,
    int X,
    int Y,
    int Width,
    int Height,
    double Confidence,
    bool IsLocked);

public sealed record AiExportPageInputPayload(
    string PageId,
    int PageNumber,
    string VersionId,
    int VersionNumber,
    string ImageStorageKey,
    string OutputType,
    IReadOnlyList<AiFragmentOverlayBoxPayload> FragmentBoxes);

public sealed record AiExportSettingsPayload(
    string Format,
    string OutputType,
    string PageSize,
    int Dpi,
    int JpgQuality,
    IReadOnlyList<int> JpgBackgroundRgb,
    bool IncludeBoundaries,
    bool IncludeConfidence,
    bool IncludeGaps);

public sealed record AiGenerateExportCommand(
    string ProjectId,
    string ExportId,
    IReadOnlyList<AiExportPageInputPayload> Pages,
    AiExportSettingsPayload Settings);

public sealed record AiGenerateExportResult(
    string ExportVersion,
    string Format,
    string OutputType,
    string OutputLabel,
    string OutputStorageKey,
    string FileName,
    string ContentType,
    long FileSizeBytes,
    string FileSha256,
    int PageCount,
    IReadOnlyList<ExportPageProvenanceDto> Pages,
    AiExportSettingsPayload Settings,
    double ProcessingMs);

public interface IAiEnhancementExportClient
{
    Task<AiEnhanceVersionResult> EnhanceAsync(
        AiEnhanceVersionCommand command,
        CancellationToken cancellationToken);

    Task<AiGenerateExportResult> GenerateExportAsync(
        AiGenerateExportCommand command,
        CancellationToken cancellationToken);
}

public interface IEnhancementService
{
    Task<EnhancedVersionResponse> EnhanceVersionAsync(
        Guid userId,
        Guid versionId,
        EnhanceVersionRequest request,
        CancellationToken cancellationToken);

    Task<(Stream Content, string ContentType, string FileName)> OpenEnhancedImageStreamAsync(
        Guid userId,
        Guid versionId,
        CancellationToken cancellationToken);

    Task<(Stream Content, string ContentType, string FileName)> OpenAiFillImageStreamAsync(
        Guid userId,
        Guid versionId,
        CancellationToken cancellationToken);
}

public interface IExportService
{
    Task<ExportedFileDetailDto> CreateExportAsync(
        Guid userId,
        Guid projectId,
        CreateExportRequest request,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<ExportedFileDetailDto>> ListProjectExportsAsync(
        Guid userId,
        Guid projectId,
        CancellationToken cancellationToken);

    Task<ExportedFileDetailDto> GetExportDetailAsync(
        Guid userId,
        Guid exportId,
        CancellationToken cancellationToken);

    Task<ExportedFileDetailDto> RetryExportAsync(
        Guid userId,
        Guid exportId,
        CancellationToken cancellationToken);

    Task<(Stream Content, string ContentType, string FileName)> OpenExportDownloadStreamAsync(
        Guid userId,
        Guid exportId,
        CancellationToken cancellationToken);
}
