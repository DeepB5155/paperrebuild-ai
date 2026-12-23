using PaperRebuild.Application.DTOs;

namespace PaperRebuild.Application.Abstractions;

public sealed record AiExtractFeaturesCommand(
    Guid FragmentId,
    string FragmentCode,
    Guid PageId,
    Guid ProjectId,
    string ImageStorageKey,
    string? MaskStorageKey,
    bool OcrEnabled,
    string Script);

public sealed record AiFragmentFeatureReport(
    string FragmentId,
    string FragmentCode,
    string FeatureVersion,
    string FeatureHash,
    GeometryFeaturesDto Geometry,
    EdgeFeaturesDto Edges,
    VisualFeaturesDto Visual,
    OcrResultDto Ocr,
    FeatureQualityIndicatorsDto QualityIndicators,
    double ProcessingMs);

public sealed record AiExtractFeaturesResult(
    string DebugOverlayStorageKey,
    AiFragmentFeatureReport Report);

public interface IAiFeatureClient
{
    Task<AiExtractFeaturesResult> ExtractAsync(
        AiExtractFeaturesCommand command,
        CancellationToken cancellationToken);
}

public interface IFeatureExtractionService
{
    Task<FragmentFeatureDetailDto> ExtractForFragmentAsync(
        Guid userId,
        Guid fragmentId,
        ExtractFeaturesRequest request,
        CancellationToken cancellationToken);

    Task<ExtractPageFeaturesResponse> ExtractForPageAsync(
        Guid userId,
        Guid pageId,
        ExtractFeaturesRequest request,
        CancellationToken cancellationToken);

    Task<FragmentFeatureDetailDto> GetFragmentFeaturesAsync(
        Guid userId,
        Guid fragmentId,
        string? featureVersion,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<FragmentFeatureDetailDto>> ListPageFeaturesAsync(
        Guid userId,
        Guid pageId,
        string? featureVersion,
        CancellationToken cancellationToken);

    Task<(Stream Content, string ContentType, string FileName)> OpenDebugOverlayStreamAsync(
        Guid userId,
        Guid fragmentId,
        string? featureVersion,
        CancellationToken cancellationToken);
}
