using PaperRebuild.Application.DTOs;

namespace PaperRebuild.Application.Abstractions;

public sealed record AiAnalyzeUploadCommand(
    Guid UploadId,
    Guid ProjectId,
    string StorageKey,
    string ExpectedSha256,
    PreprocessConfigDto Config);

public sealed record AiAnalyzeUploadResult(
    string SourceStorageKey,
    string WorkingStorageKey,
    string PreviewStorageKey,
    string ThumbnailStorageKey,
    string WorkingSha256,
    string AlgorithmVersion,
    string ConfigHash,
    string SourceSha256,
    QualityMetricsDto Metrics,
    IReadOnlyList<QualityWarningDto> Warnings,
    IReadOnlyList<string> RetakeSuggestions,
    CoordinateTransformDto CoordinateTransform,
    double ProcessingMs);

public interface IAiPreprocessingClient
{
    Task<AiAnalyzeUploadResult> AnalyzeAsync(
        AiAnalyzeUploadCommand command,
        CancellationToken cancellationToken);
}

public interface IPreprocessingService
{
    Task<UploadQualityReportDto> AnalyzeUploadAsync(
        Guid userId,
        Guid uploadId,
        PreprocessUploadRequest request,
        CancellationToken cancellationToken);

    Task<BatchPreprocessResponse> AnalyzeProjectAsync(
        Guid userId,
        Guid projectId,
        PreprocessUploadRequest request,
        CancellationToken cancellationToken);

    Task<UploadQualityReportDto> GetQualityReportAsync(
        Guid userId,
        Guid uploadId,
        CancellationToken cancellationToken);

    Task<(Stream Content, string ContentType, string FileName)> OpenDerivedAssetStreamAsync(
        Guid userId,
        Guid uploadId,
        string assetKind,
        CancellationToken cancellationToken);
}
