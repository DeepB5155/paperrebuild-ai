using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Entities;
using PaperRebuild.Domain.Exceptions;
using PaperRebuild.Infrastructure.Persistence;

namespace PaperRebuild.Infrastructure.Features;

public sealed class FeatureExtractionService(
    PaperRebuildDbContext dbContext,
    IResourceOwnershipService ownershipService,
    IAiFeatureClient aiClient,
    IObjectStorageService objectStorage,
    ICorrelationIdAccessor correlationIdAccessor,
    TimeProvider timeProvider,
    ILogger<FeatureExtractionService> logger) : IFeatureExtractionService
{
    private const string CurrentFeatureVersion = "1.0.0";

    private static readonly JsonSerializerOptions CamelJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public async Task<FragmentFeatureDetailDto> ExtractForFragmentAsync(
        Guid userId,
        Guid fragmentId,
        ExtractFeaturesRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureFragmentOwnerAsync(fragmentId, userId, cancellationToken);

        var fragment = await dbContext.Fragments
            .Include(f => f.Page)
            .Include(f => f.Features)
            .SingleOrDefaultAsync(f => f.Id == fragmentId && !f.IsDeleted, cancellationToken)
            ?? throw new NotFoundException("Fragment", fragmentId);

        var existing = fragment.Features
            .FirstOrDefault(ff => string.Equals(ff.FeatureVersion, CurrentFeatureVersion, StringComparison.OrdinalIgnoreCase));

        // Return cached deterministic features only if version matches and caller didn't request re-run
        // or toggle OCR when prior run didn't include/exclude OCR.
        if (!request.Force && existing is not null)
        {
            var dto = MapToDto(fragment.FragmentCode, existing);
            if (dto.Ocr.Status != "disabled" || !request.OcrEnabled)
            {
                return dto;
            }
        }

        var aiResult = await aiClient.ExtractAsync(
            new AiExtractFeaturesCommand(
                fragment.Id,
                fragment.FragmentCode,
                fragment.PageId,
                fragment.Page.ProjectId,
                fragment.ImageStorageKey,
                fragment.MaskStorageKey,
                request.OcrEnabled,
                string.IsNullOrWhiteSpace(request.Script) ? "latin" : request.Script.Trim().ToLowerInvariant()),
            cancellationToken);

        var now = timeProvider.GetUtcNow();
        var rep = aiResult.Report;

        var record = existing;
        if (record is null)
        {
            record = new FragmentFeature
            {
                Id = Guid.NewGuid(),
                FragmentId = fragment.Id,
                FeatureVersion = rep.FeatureVersion,
                CreatedAt = now
            };
            dbContext.FragmentFeatures.Add(record);
        }

        record.OcrText = string.IsNullOrWhiteSpace(rep.Ocr.RecognizedText) ? null : rep.Ocr.RecognizedText;
        record.OcrDataJson = JsonSerializer.Serialize(rep.Ocr, CamelJson);
        record.EdgeFeaturesJson = JsonSerializer.Serialize(rep.Edges, CamelJson);
        record.GeometryFeaturesJson = JsonSerializer.Serialize(rep.Geometry, CamelJson);
        record.VisualFeaturesJson = JsonSerializer.Serialize(rep.Visual, CamelJson);
        record.QualityIndicatorsJson = JsonSerializer.Serialize(rep.QualityIndicators, CamelJson);
        record.DebugOverlayStorageKey = aiResult.DebugOverlayStorageKey;
        record.FeatureHash = rep.FeatureHash;
        record.ProcessingMs = rep.ProcessingMs;
        record.UpdatedAt = now;

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = fragment.Page.ProjectId,
            Action = "fragment.features_extracted",
            EntityType = "fragment",
            EntityId = fragment.Id,
            MetadataJson = JsonSerializer.Serialize(new
            {
                fragment.FragmentCode,
                record.FeatureVersion,
                OcrStatus = rep.Ocr.Status,
                rep.Ocr.BoxCount,
                rep.QualityIndicators.FeatureQualityScore
            }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Persisted features v{Version} for fragment {Code}: ocr={OcrStatus}, quality={Quality}",
            record.FeatureVersion,
            fragment.FragmentCode,
            rep.Ocr.Status,
            rep.QualityIndicators.FeatureQualityScore);

        return MapToDto(fragment.FragmentCode, record);
    }

    public async Task<ExtractPageFeaturesResponse> ExtractForPageAsync(
        Guid userId,
        Guid pageId,
        ExtractFeaturesRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsurePageOwnerAsync(pageId, userId, cancellationToken);

        var fragmentIds = await dbContext.Fragments
            .AsNoTracking()
            .Where(f => f.PageId == pageId && !f.IsDeleted)
            .OrderBy(f => f.FragmentCode)
            .Select(f => f.Id)
            .ToListAsync(cancellationToken);

        if (fragmentIds.Count == 0)
        {
            throw new DomainValidationException("No active segmented fragments found on this page yet.");
        }

        var results = new List<FragmentFeatureDetailDto>(fragmentIds.Count);
        foreach (var fragmentId in fragmentIds)
        {
            results.Add(await ExtractForFragmentAsync(userId, fragmentId, request, cancellationToken));
        }

        return new ExtractPageFeaturesResponse(pageId, results, fragmentIds.Count, results.Count);
    }

    public async Task<FragmentFeatureDetailDto> GetFragmentFeaturesAsync(
        Guid userId,
        Guid fragmentId,
        string? featureVersion,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureFragmentOwnerAsync(fragmentId, userId, cancellationToken);

        var fragment = await dbContext.Fragments
            .AsNoTracking()
            .Include(f => f.Features)
            .SingleOrDefaultAsync(f => f.Id == fragmentId && !f.IsDeleted, cancellationToken)
            ?? throw new NotFoundException("Fragment", fragmentId);

        var record = string.IsNullOrWhiteSpace(featureVersion)
            ? fragment.Features.OrderByDescending(ff => ff.UpdatedAt).FirstOrDefault()
            : fragment.Features.FirstOrDefault(ff => ff.FeatureVersion == featureVersion);

        if (record is null)
        {
            throw new NotFoundException("FragmentFeature", fragmentId);
        }

        return MapToDto(fragment.FragmentCode, record);
    }

    public async Task<IReadOnlyList<FragmentFeatureDetailDto>> ListPageFeaturesAsync(
        Guid userId,
        Guid pageId,
        string? featureVersion,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsurePageOwnerAsync(pageId, userId, cancellationToken);

        var fragments = await dbContext.Fragments
            .AsNoTracking()
            .Include(f => f.Features)
            .Where(f => f.PageId == pageId && !f.IsDeleted)
            .OrderBy(f => f.FragmentCode)
            .ToListAsync(cancellationToken);

        var output = new List<FragmentFeatureDetailDto>();
        foreach (var f in fragments)
        {
            var rec = string.IsNullOrWhiteSpace(featureVersion)
                ? f.Features.OrderByDescending(ff => ff.UpdatedAt).FirstOrDefault()
                : f.Features.FirstOrDefault(ff => ff.FeatureVersion == featureVersion);
            if (rec is not null)
            {
                output.Add(MapToDto(f.FragmentCode, rec));
            }
        }

        return output;
    }

    public async Task<(Stream Content, string ContentType, string FileName)> OpenDebugOverlayStreamAsync(
        Guid userId,
        Guid fragmentId,
        string? featureVersion,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureFragmentOwnerAsync(fragmentId, userId, cancellationToken);

        var fragment = await dbContext.Fragments
            .AsNoTracking()
            .Include(f => f.Features)
            .SingleOrDefaultAsync(f => f.Id == fragmentId && !f.IsDeleted, cancellationToken)
            ?? throw new NotFoundException("Fragment", fragmentId);

        var record = string.IsNullOrWhiteSpace(featureVersion)
            ? fragment.Features.OrderByDescending(ff => ff.UpdatedAt).FirstOrDefault()
            : fragment.Features.FirstOrDefault(ff => ff.FeatureVersion == featureVersion);

        if (record is null || string.IsNullOrWhiteSpace(record.DebugOverlayStorageKey))
        {
            throw new NotFoundException("FeatureDebugOverlay", fragmentId);
        }

        var stream = await objectStorage.GetObjectAsync(record.DebugOverlayStorageKey, cancellationToken);
        return (stream, "image/png", $"{fragment.FragmentCode}_features_debug.png");
    }

    private static FragmentFeatureDetailDto MapToDto(string fragmentCode, FragmentFeature entity)
    {
        var geometry = JsonSerializer.Deserialize<GeometryFeaturesDto>(entity.GeometryFeaturesJson ?? "{}", CamelJson)!;
        var edges = JsonSerializer.Deserialize<EdgeFeaturesDto>(entity.EdgeFeaturesJson ?? "{}", CamelJson)!;
        var visual = JsonSerializer.Deserialize<VisualFeaturesDto>(entity.VisualFeaturesJson ?? "{}", CamelJson)!;
        var ocr = JsonSerializer.Deserialize<OcrResultDto>(entity.OcrDataJson ?? "{}", CamelJson)!;
        var quality = JsonSerializer.Deserialize<FeatureQualityIndicatorsDto>(entity.QualityIndicatorsJson ?? "{}", CamelJson)!;

        return new FragmentFeatureDetailDto(
            entity.Id,
            entity.FragmentId,
            fragmentCode,
            entity.FeatureVersion,
            entity.FeatureHash ?? string.Empty,
            !string.IsNullOrWhiteSpace(entity.DebugOverlayStorageKey),
            entity.OcrText,
            geometry,
            edges,
            visual,
            ocr,
            quality,
            entity.ProcessingMs,
            entity.CreatedAt,
            entity.UpdatedAt);
    }
}
