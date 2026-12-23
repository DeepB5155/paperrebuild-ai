using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Entities;
using PaperRebuild.Domain.Enums;
using PaperRebuild.Domain.Exceptions;
using PaperRebuild.Infrastructure.Persistence;

namespace PaperRebuild.Infrastructure.Reconstruction;

public sealed class OriginalRenderService(
    PaperRebuildDbContext dbContext,
    IResourceOwnershipService ownershipService,
    IAiRenderingClient aiRenderingClient,
    IReconstructionSolverService solverService,
    IObjectStorageService objectStorage,
    ICorrelationIdAccessor correlationIdAccessor,
    TimeProvider timeProvider,
    ILogger<OriginalRenderService> logger) : IOriginalRenderService
{
    private const string CurrentRendererVersion = "1.0.0";
    private static readonly JsonSerializerOptions CamelJson = ReconstructionVersionMapper.CamelJson;

    public async Task<RenderedVersionResponse> RenderVersionAsync(
        Guid userId,
        Guid versionId,
        RenderOriginalRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureVersionOwnerAsync(versionId, userId, cancellationToken);

        var source = await dbContext.ReconstructionVersions
            .AsNoTracking()
            .Include(v => v.Job)
            .ThenInclude(j => j.Page)
            .Include(v => v.Placements)
            .ThenInclude(p => p.Fragment)
            .ThenInclude(f => f.Upload)
            .Include(v => v.Placements)
            .ThenInclude(p => p.Fragment)
            .ThenInclude(f => f.Features)
            .SingleOrDefaultAsync(v => v.Id == versionId, cancellationToken)
            ?? throw new NotFoundException("ReconstructionVersion", versionId);

        var page = source.Job.Page;

        if (!string.IsNullOrWhiteSpace(request.IdempotencyKey))
        {
            var existingJob = await dbContext.ReconstructionJobs
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    j => j.PageId == page.Id && j.IdempotencyKey == request.IdempotencyKey.Trim(),
                    cancellationToken);

            if (existingJob is not null &&
                existingJob.Status is JobStatus.Completed or JobStatus.RequiresReview)
            {
                var existingVersion = await dbContext.ReconstructionVersions
                    .AsNoTracking()
                    .Where(v => v.JobId == existingJob.Id)
                    .OrderByDescending(v => v.VersionNumber)
                    .FirstOrDefaultAsync(cancellationToken);

                if (existingVersion is not null)
                {
                    var existingDetail = await solverService.GetVersionDetailAsync(userId, existingVersion.Id, cancellationToken);
                    if (existingDetail.Render is not null)
                    {
                        return new RenderedVersionResponse(
                            existingDetail.Render.SourceVersionId ?? versionId,
                            existingDetail,
                            existingDetail.Render);
                    }
                }
            }
        }

        if (source.Placements.Count == 0)
        {
            throw new DomainValidationException(
                "Cannot render original composite because this reconstruction version has zero placed fragments.");
        }

        var sourceMeta = JsonSerializer.Deserialize<StoredVersionMetadata>(source.MetadataJson, CamelJson)
            ?? throw new DomainValidationException("Stored reconstruction metadata is invalid.");

        var interpolation = string.Equals(request.Interpolation, "bilinear", StringComparison.OrdinalIgnoreCase)
            ? "bilinear"
            : "nearest";

        var newVersionId = Guid.NewGuid();
        var orderedPlacements = source.Placements.OrderBy(p => p.Fragment.FragmentCode).ToList();
        var aiInputs = orderedPlacements.Select(p =>
        {
            sourceMeta.PlacementMeta.TryGetValue(p.FragmentId, out var pm);
            var frag = p.Fragment;
            var w = Math.Max(1, frag.Width ?? frag.SourceWidth);
            var h = Math.Max(1, frag.Height ?? frag.SourceHeight);
            var latestOcrJson = frag.Features
                .OrderByDescending(ff => ff.UpdatedAt)
                .Select(ff => ff.OcrDataJson)
                .FirstOrDefault();

            return new AiRenderFragmentInputPayload(
                frag.Id.ToString(),
                frag.FragmentCode,
                frag.UploadId.ToString(),
                frag.Upload.Sha256Hash,
                frag.ImageStorageKey,
                frag.MaskStorageKey,
                p.X,
                p.Y,
                p.Rotation,
                p.Scale,
                p.Confidence ?? 0.5,
                p.IsLocked,
                p.IsVerified,
                p.PlacementSource == PlacementSource.Manual ? "manual" : "automatic",
                pm?.ComponentId ?? "C01",
                w,
                h,
                TryExtractOcrOrientation(latestOcrJson));
        }).ToList();

        var unplacedInputs = sourceMeta.UnplacedFragments
            .Select(u => new AiRenderUnplacedInputPayload(u.FragmentId.ToString(), u.FragmentCode, u.Reason))
            .ToList();

        var canvasBounds = sourceMeta.CanvasBounds;
        var canvasSpec = new AiRenderCanvasSpecPayload(
            canvasBounds.MinX,
            canvasBounds.MinY,
            canvasBounds.MaxX,
            canvasBounds.MaxY,
            canvasBounds.Width,
            canvasBounds.Height,
            canvasBounds.TargetPageWidth,
            canvasBounds.TargetPageHeight);

        var configPayload = new AiRenderConfigPayload(
            Math.Clamp(request.MaxRenderDimensionPx, 256, 12000),
            interpolation,
            Math.Clamp(request.OverlapErrorRatioThreshold, 0.0, 1.0),
            Math.Clamp(request.LowConfidenceThreshold, 0.0, 1.0),
            request.SeamlessMode,
            Math.Clamp(request.SeamRefinePx, 0, 20),
            request.EqualizeExposure,
            Math.Clamp(request.FeatherRadiusPx, 0.0, 12.0),
            Math.Clamp(request.BridgeMicroGapsPx, 0, 16),
            request.CropToContent,
            request.AutoUpright,
            request.StitchComponents);

        var startedAt = timeProvider.GetUtcNow();
        var job = new ReconstructionJob
        {
            Id = Guid.NewGuid(),
            PageId = page.Id,
            JobType = "render_original",
            Status = JobStatus.Processing,
            ProgressPercent = 25,
            CurrentStage = "original_pixel_compositing",
            ConfigJson = JsonSerializer.Serialize(new { sourceVersionId = versionId, configPayload }, CamelJson),
            AlgorithmVersion = CurrentRendererVersion,
            IdempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey) ? null : request.IdempotencyKey.Trim(),
            CorrelationId = correlationIdAccessor.CorrelationId,
            StartedAt = startedAt,
            CreatedAt = startedAt
        };
        dbContext.ReconstructionJobs.Add(job);
        await dbContext.SaveChangesAsync(cancellationToken);

        AiRenderOriginalResult aiResult;
        try
        {
            aiResult = await aiRenderingClient.RenderOriginalAsync(
                new AiRenderOriginalCommand(
                    page.ProjectId.ToString(),
                    page.Id.ToString(),
                    newVersionId.ToString(),
                    aiInputs,
                    unplacedInputs,
                    canvasSpec,
                    configPayload),
                cancellationToken);
        }
        catch (DomainException ex)
        {
            job.Status = JobStatus.Failed;
            job.ErrorCode = ex.ErrorCode;
            job.ErrorMessage = ex.Message;
            job.CompletedAt = timeProvider.GetUtcNow();
            await dbContext.SaveChangesAsync(cancellationToken);
            throw;
        }

        var maxVersion = await dbContext.ReconstructionVersions
            .Where(v => v.Job.PageId == page.Id)
            .MaxAsync(v => (int?)v.VersionNumber, cancellationToken) ?? 0;

        var completedAt = timeProvider.GetUtcNow();
        var rep = aiResult.Report;
        var renderDto = new RenderOutputReportDto(
            versionId,
            rep.RendererVersion,
            rep.CoordinateConvention,
            rep.RenderScale,
            rep.CanvasWidth,
            rep.CanvasHeight,
            aiResult.OriginalOutputStorageKey,
            aiResult.PreviewOutputStorageKey,
            rep.OutputSha256,
            rep.PreviewSha256,
            rep.ValidationReport,
            rep.FragmentProvenance,
            rep.PixelProvenanceSummary,
            rep.ProcessingMs,
            aiResult.SeamlessOutputStorageKey,
            rep.SeamlessSha256,
            rep.AssemblySteps);

        var nextMeta = sourceMeta with { RenderReport = renderDto };
        var renderedVersion = new ReconstructionVersion
        {
            Id = newVersionId,
            JobId = job.Id,
            VersionNumber = maxVersion + 1,
            OriginalOutputStorageKey = aiResult.OriginalOutputStorageKey,
            MetadataJson = JsonSerializer.Serialize(nextMeta, CamelJson),
            CreatedAt = completedAt,
            CreatedByUserId = userId
        };
        dbContext.ReconstructionVersions.Add(renderedVersion);

        foreach (var p in orderedPlacements)
        {
            dbContext.FragmentPlacements.Add(new FragmentPlacement
            {
                Id = Guid.NewGuid(),
                VersionId = renderedVersion.Id,
                FragmentId = p.FragmentId,
                X = p.X,
                Y = p.Y,
                Rotation = p.Rotation,
                Scale = p.Scale,
                Confidence = p.Confidence,
                IsLocked = p.IsLocked,
                IsVerified = p.IsVerified,
                PlacementSource = p.PlacementSource,
                CreatedAt = completedAt
            });
        }

        job.Status = rep.ValidationReport.IsValid ? JobStatus.Completed : JobStatus.RequiresReview;
        job.ProgressPercent = 100;
        job.CurrentStage = "completed";
        job.CompletedAt = completedAt;

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = page.ProjectId,
            Action = "reconstruction.original_rendered",
            EntityType = "ReconstructionVersion",
            EntityId = renderedVersion.Id,
            MetadataJson = JsonSerializer.Serialize(new
            {
                sourceVersionId = versionId,
                renderedVersion.VersionNumber,
                rep.CanvasWidth,
                rep.CanvasHeight,
                rep.OutputSha256,
                rep.ValidationReport.IsValid,
                rep.ValidationReport.OverlapPixelCount,
                rep.PixelProvenanceSummary.TraceablePixels
            }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = completedAt
        });

        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Rendered immutable original composite version {VersionNumber} ({VersionId}) from {SourceId}: size={W}x{H} valid={Valid} sha={Sha}",
            renderedVersion.VersionNumber,
            renderedVersion.Id,
            versionId,
            rep.CanvasWidth,
            rep.CanvasHeight,
            rep.ValidationReport.IsValid,
            rep.OutputSha256[..Math.Min(12, rep.OutputSha256.Length)]);

        var detail = await solverService.GetVersionDetailAsync(userId, renderedVersion.Id, cancellationToken);
        return new RenderedVersionResponse(versionId, detail, renderDto);
    }

    public async Task<RenderOutputReportDto> GetValidationReportAsync(
        Guid userId,
        Guid versionId,
        CancellationToken cancellationToken)
    {
        var detail = await solverService.GetVersionDetailAsync(userId, versionId, cancellationToken);
        return detail.Render
            ?? throw new NotFoundException("RenderReport", versionId);
    }

    public async Task<(Stream Content, string ContentType, string FileName)> OpenOriginalImageStreamAsync(
        Guid userId,
        Guid versionId,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureVersionOwnerAsync(versionId, userId, cancellationToken);

        var version = await dbContext.ReconstructionVersions
            .AsNoTracking()
            .SingleOrDefaultAsync(v => v.Id == versionId, cancellationToken)
            ?? throw new NotFoundException("ReconstructionVersion", versionId);

        if (string.IsNullOrWhiteSpace(version.OriginalOutputStorageKey))
        {
            throw new NotFoundException("OriginalReconstructionImage", versionId);
        }

        var stream = await objectStorage.GetObjectAsync(version.OriginalOutputStorageKey, cancellationToken);
        return (stream, "image/png", $"reconstruction_v{version.VersionNumber}_original.png");
    }

    public async Task<(Stream Content, string ContentType, string FileName)> OpenPreviewImageStreamAsync(
        Guid userId,
        Guid versionId,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureVersionOwnerAsync(versionId, userId, cancellationToken);

        var version = await dbContext.ReconstructionVersions
            .AsNoTracking()
            .SingleOrDefaultAsync(v => v.Id == versionId, cancellationToken)
            ?? throw new NotFoundException("ReconstructionVersion", versionId);

        var meta = JsonSerializer.Deserialize<StoredVersionMetadata>(version.MetadataJson, CamelJson);
        var key = meta?.RenderReport?.PreviewOutputStorageKey;
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new NotFoundException("ReconstructionPreviewImage", versionId);
        }

        var stream = await objectStorage.GetObjectAsync(key, cancellationToken);
        return (stream, "image/png", $"reconstruction_v{version.VersionNumber}_preview.png");
    }

    public async Task<(Stream Content, string ContentType, string FileName)> OpenSeamlessImageStreamAsync(
        Guid userId,
        Guid versionId,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureVersionOwnerAsync(versionId, userId, cancellationToken);

        var version = await dbContext.ReconstructionVersions
            .AsNoTracking()
            .SingleOrDefaultAsync(v => v.Id == versionId, cancellationToken)
            ?? throw new NotFoundException("ReconstructionVersion", versionId);

        var meta = JsonSerializer.Deserialize<StoredVersionMetadata>(version.MetadataJson, CamelJson);
        var key = meta?.RenderReport?.SeamlessOutputStorageKey;
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new NotFoundException("SeamlessReconstructionImage", versionId);
        }

        var stream = await objectStorage.GetObjectAsync(key, cancellationToken);
        return (stream, "image/png", $"reconstruction_v{version.VersionNumber}_seamless.png");
    }

    public async Task<IReadOnlyList<AssemblyStepFrameDto>> GetAssemblyStepsAsync(
        Guid userId,
        Guid versionId,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureVersionOwnerAsync(versionId, userId, cancellationToken);

        var version = await dbContext.ReconstructionVersions
            .AsNoTracking()
            .SingleOrDefaultAsync(v => v.Id == versionId, cancellationToken)
            ?? throw new NotFoundException("ReconstructionVersion", versionId);

        var meta = JsonSerializer.Deserialize<StoredVersionMetadata>(version.MetadataJson, CamelJson);
        var steps = meta?.RenderReport?.AssemblySteps;
        return steps ?? [];
    }

    public async Task<(Stream Content, string ContentType, string FileName)> OpenAssemblyStepImageStreamAsync(
        Guid userId,
        Guid versionId,
        int stepIndex,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureVersionOwnerAsync(versionId, userId, cancellationToken);

        var version = await dbContext.ReconstructionVersions
            .AsNoTracking()
            .SingleOrDefaultAsync(v => v.Id == versionId, cancellationToken)
            ?? throw new NotFoundException("ReconstructionVersion", versionId);

        var meta = JsonSerializer.Deserialize<StoredVersionMetadata>(version.MetadataJson, CamelJson);
        var step = meta?.RenderReport?.AssemblySteps?.FirstOrDefault(s => s.StepIndex == stepIndex);
        if (step is null || string.IsNullOrWhiteSpace(step.ImageStorageKey))
        {
            throw new NotFoundException("AssemblyStepFrame", $"{versionId}:{stepIndex}");
        }

        var stream = await objectStorage.GetObjectAsync(step.ImageStorageKey, cancellationToken);
        return (stream, "image/png", $"reconstruction_v{version.VersionNumber}_step_{stepIndex:D2}.png");
    }

    private static double? TryExtractOcrOrientation(string? ocrDataJson)
    {
        if (string.IsNullOrWhiteSpace(ocrDataJson))
        {
            return null;
        }

        try
        {
            var ocr = JsonSerializer.Deserialize<OcrResultDto>(ocrDataJson, CamelJson);
            if (ocr is not null && ocr.OcrAvailable &&
                ((ocr.BoxCount >= 2 && ocr.MeanConfidence >= 0.58) ||
                 (ocr.BoxCount == 1 && ocr.MeanConfidence >= 0.85)))
            {
                return ocr.DominantOrientationDeg;
            }
        }
        catch
        {
            // Ignore malformed legacy OCR blobs; composite stitcher falls back cleanly.
        }

        return null;
    }
}
