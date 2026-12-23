using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Entities;
using PaperRebuild.Domain.Enums;
using PaperRebuild.Domain.Exceptions;
using PaperRebuild.Infrastructure.Persistence;

namespace PaperRebuild.Infrastructure.Uploads;

public sealed class PreprocessingService(
    PaperRebuildDbContext dbContext,
    IResourceOwnershipService ownershipService,
    IAiPreprocessingClient aiClient,
    IObjectStorageService objectStorage,
    ICorrelationIdAccessor correlationIdAccessor,
    TimeProvider timeProvider,
    ILogger<PreprocessingService> logger) : IPreprocessingService
{
    private const string CurrentAlgorithmVersion = "1.0.0";

    private static readonly JsonSerializerOptions CamelJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly JsonSerializerOptions SnakeJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    public async Task<UploadQualityReportDto> AnalyzeUploadAsync(
        Guid userId,
        Guid uploadId,
        PreprocessUploadRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureUploadOwnerAsync(uploadId, userId, cancellationToken);

        var upload = await dbContext.Uploads
            .Include(u => u.PreprocessingResult)
            .SingleOrDefaultAsync(u => u.Id == uploadId && !u.IsDeleted, cancellationToken)
            ?? throw new NotFoundException("Upload", uploadId);

        var config = request.Config ?? new PreprocessConfigDto();
        var configHash = ComputeConfigHash(config);

        if (!request.Force &&
            upload.PreprocessingResult is not null &&
            string.Equals(upload.PreprocessingResult.ConfigHash, configHash, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(upload.PreprocessingResult.SourceSha256Hash, upload.Sha256Hash, StringComparison.OrdinalIgnoreCase))
        {
            return MapToDto(upload.Id, upload.ProjectId, upload.PreprocessingResult);
        }

        var aiResult = await aiClient.AnalyzeAsync(
            new AiAnalyzeUploadCommand(
                upload.Id,
                upload.ProjectId,
                upload.StorageKey,
                upload.Sha256Hash,
                config),
            cancellationToken);

        var now = timeProvider.GetUtcNow();
        var status = ParseQualityStatus(aiResult.Metrics.QualityStatus);

        var record = upload.PreprocessingResult;
        if (record is null)
        {
            record = new UploadPreprocessingResult
            {
                Id = Guid.NewGuid(),
                UploadId = upload.Id,
                CreatedAt = now
            };
            dbContext.UploadPreprocessingResults.Add(record);
        }

        record.AlgorithmVersion = aiResult.AlgorithmVersion;
        record.ConfigHash = aiResult.ConfigHash;
        record.ConfigJson = JsonSerializer.Serialize(config, CamelJson);
        record.SourceSha256Hash = aiResult.SourceSha256;
        record.WorkingStorageKey = aiResult.WorkingStorageKey;
        record.PreviewStorageKey = aiResult.PreviewStorageKey;
        record.ThumbnailStorageKey = aiResult.ThumbnailStorageKey;
        record.WorkingSha256Hash = aiResult.WorkingSha256;
        record.QualityScore = aiResult.Metrics.QualityScore;
        record.QualityStatus = status;
        record.WarningCount = aiResult.Warnings.Count;
        record.MetricsJson = JsonSerializer.Serialize(aiResult.Metrics, CamelJson);
        record.WarningsJson = JsonSerializer.Serialize(aiResult.Warnings, CamelJson);
        record.RetakeSuggestionsJson = JsonSerializer.Serialize(aiResult.RetakeSuggestions, CamelJson);
        record.CoordinateTransformJson = JsonSerializer.Serialize(aiResult.CoordinateTransform, CamelJson);
        record.ProcessingMs = aiResult.ProcessingMs;
        record.UpdatedAt = now;

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = upload.ProjectId,
            Action = "upload.preprocessed",
            EntityType = "upload",
            EntityId = upload.Id,
            MetadataJson = JsonSerializer.Serialize(new
            {
                record.AlgorithmVersion,
                record.QualityScore,
                QualityStatus = record.QualityStatus.ToString(),
                record.WarningCount
            }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Saved Phase 6 preprocessing result for upload {UploadId}: score={Score}, status={Status}, warnings={Warnings}",
            upload.Id,
            record.QualityScore,
            record.QualityStatus,
            record.WarningCount);

        return MapToDto(upload.Id, upload.ProjectId, record);
    }

    public async Task<BatchPreprocessResponse> AnalyzeProjectAsync(
        Guid userId,
        Guid projectId,
        PreprocessUploadRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureProjectOwnerAsync(projectId, userId, cancellationToken);

        var uploadIds = await dbContext.Uploads
            .AsNoTracking()
            .Where(u => u.ProjectId == projectId && !u.IsDeleted && u.ReplacedByUploadId == null)
            .OrderBy(u => u.CreatedAt)
            .Select(u => u.Id)
            .ToListAsync(cancellationToken);

        var processed = new List<UploadQualityReportDto>(uploadIds.Count);
        var failed = 0;

        foreach (var uploadId in uploadIds)
        {
            try
            {
                processed.Add(await AnalyzeUploadAsync(userId, uploadId, request, cancellationToken));
            }
            catch (DomainValidationException ex)
            {
                failed++;
                logger.LogWarning("Preprocessing validation error for upload {UploadId}: {Message}", uploadId, ex.Message);
            }
        }

        return new BatchPreprocessResponse(processed, uploadIds.Count, processed.Count, failed);
    }

    public async Task<UploadQualityReportDto> GetQualityReportAsync(
        Guid userId,
        Guid uploadId,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureUploadOwnerAsync(uploadId, userId, cancellationToken);

        var upload = await dbContext.Uploads
            .AsNoTracking()
            .Include(u => u.PreprocessingResult)
            .SingleOrDefaultAsync(u => u.Id == uploadId && !u.IsDeleted, cancellationToken)
            ?? throw new NotFoundException("Upload", uploadId);

        if (upload.PreprocessingResult is null)
        {
            throw new NotFoundException("UploadPreprocessingResult", uploadId);
        }

        return MapToDto(upload.Id, upload.ProjectId, upload.PreprocessingResult);
    }

    public async Task<(Stream Content, string ContentType, string FileName)> OpenDerivedAssetStreamAsync(
        Guid userId,
        Guid uploadId,
        string assetKind,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureUploadOwnerAsync(uploadId, userId, cancellationToken);

        var upload = await dbContext.Uploads
            .AsNoTracking()
            .Include(u => u.PreprocessingResult)
            .SingleOrDefaultAsync(u => u.Id == uploadId && !u.IsDeleted, cancellationToken)
            ?? throw new NotFoundException("Upload", uploadId);

        string key;
        string contentType;
        switch (assetKind.ToLowerInvariant())
        {
            case "thumbnail":
                key = upload.PreprocessingResult?.ThumbnailStorageKey
                    ?? throw new NotFoundException("UploadThumbnail", uploadId);
                contentType = "image/png";
                break;
            case "preview":
                key = upload.PreprocessingResult?.PreviewStorageKey
                    ?? upload.PreprocessingResult?.WorkingStorageKey
                    ?? upload.WorkingStorageKey
                    ?? upload.StorageKey;
                contentType = key == upload.StorageKey ? upload.ContentType : "image/png";
                break;
            default:
                key = upload.PreprocessingResult?.WorkingStorageKey
                    ?? upload.WorkingStorageKey
                    ?? upload.StorageKey;
                contentType = key == upload.StorageKey ? upload.ContentType : "image/png";
                break;
        }

        var stream = await objectStorage.GetObjectAsync(key, cancellationToken);
        return (stream, contentType, upload.OriginalFilename);
    }

    private static string ComputeConfigHash(PreprocessConfigDto config)
    {
        // Keep aligned with Python PreprocessingConfig.config_hash() ordering & serialization rules.
        var orderedConfig = new SortedDictionary<string, object?>
        {
            ["apply_exif_orientation"] = config.ApplyExifOrientation,
            ["apply_perspective_correction"] = config.ApplyPerspectiveCorrection,
            ["blur_threshold"] = config.BlurThreshold,
            ["max_glare_ratio"] = config.MaxGlareRatio,
            ["max_perspective_skew_deg"] = config.MaxPerspectiveSkewDeg,
            ["max_shadow_imbalance"] = config.MaxShadowImbalance,
            ["min_contrast_rms"] = config.MinContrastRms,
            ["min_dimension_warning_px"] = config.MinDimensionWarningPx,
            ["normalize_color_space"] = config.NormalizeColorSpace,
            ["perspective_min_skew_deg"] = config.PerspectiveMinSkewDeg,
            ["preview_max_dim"] = config.PreviewMaxDim,
            ["thumbnail_max_dim"] = config.ThumbnailMaxDim
        };

        var payload = new SortedDictionary<string, object?>
        {
            ["config"] = orderedConfig,
            ["version"] = CurrentAlgorithmVersion
        };

        var canonical = JsonSerializer.Serialize(payload, SnakeJson);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    private static QualityStatus ParseQualityStatus(string raw) => raw.Trim().ToLowerInvariant() switch
    {
        "good" => QualityStatus.Good,
        "poor" => QualityStatus.Poor,
        _ => QualityStatus.Warning
    };

    private static UploadQualityReportDto MapToDto(Guid uploadId, Guid projectId, UploadPreprocessingResult entity)
    {
        var metrics = JsonSerializer.Deserialize<QualityMetricsDto>(entity.MetricsJson, CamelJson)!;
        var warnings = JsonSerializer.Deserialize<IReadOnlyList<QualityWarningDto>>(entity.WarningsJson, CamelJson) ?? [];
        var suggestions = JsonSerializer.Deserialize<IReadOnlyList<string>>(entity.RetakeSuggestionsJson, CamelJson) ?? [];
        var transform = JsonSerializer.Deserialize<CoordinateTransformDto>(entity.CoordinateTransformJson, CamelJson)!;

        return new UploadQualityReportDto(
            uploadId,
            projectId,
            entity.AlgorithmVersion,
            entity.ConfigHash,
            entity.SourceSha256Hash,
            entity.WorkingSha256Hash,
            entity.QualityScore,
            entity.QualityStatus,
            !string.IsNullOrWhiteSpace(entity.ThumbnailStorageKey),
            !string.IsNullOrWhiteSpace(entity.PreviewStorageKey),
            metrics,
            warnings,
            suggestions,
            transform,
            entity.ProcessingMs,
            entity.UpdatedAt);
    }
}
