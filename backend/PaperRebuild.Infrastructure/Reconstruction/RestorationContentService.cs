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

public sealed class RestorationContentService(
    PaperRebuildDbContext dbContext,
    IResourceOwnershipService ownershipService,
    IFeatureExtractionService featureService,
    IOriginalRenderService renderService,
    IReconstructionSolverService solverService,
    IAiRestorationContentClient aiClient,
    IObjectStorageService objectStorage,
    ICorrelationIdAccessor correlationIdAccessor,
    TimeProvider timeProvider,
    ILogger<RestorationContentService> logger) : IRestorationContentService
{
    private const string CurrentRestorationVersion = "1.0.0";
    private static readonly JsonSerializerOptions CamelJson = ReconstructionVersionMapper.CamelJson;

    public async Task<ContentIntelligenceDto> AnalyzePageContentAsync(
        Guid userId,
        Guid projectId,
        Guid pageId,
        AnalyzePageContentRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureProjectOwnerAsync(projectId, userId, cancellationToken);
        await ownershipService.EnsurePageOwnerAsync(pageId, userId, cancellationToken);

        var page = await dbContext.DocumentPages
            .AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == pageId && p.ProjectId == projectId, cancellationToken)
            ?? throw new NotFoundException("DocumentPage", pageId);

        var fragments = await dbContext.Fragments
            .Include(f => f.Features)
            .Where(f => f.PageId == page.Id && !f.IsDeleted)
            .OrderBy(f => f.FragmentCode)
            .ToListAsync(cancellationToken);

        var inputs = new List<AiAnalyzeContentFragmentItem>(fragments.Count);
        foreach (var frag in fragments)
        {
            var feat = frag.Features.OrderByDescending(ff => ff.UpdatedAt).FirstOrDefault();
            FragmentFeatureDetailDto detail = feat is null
                ? await featureService.ExtractForFragmentAsync(userId, frag.Id, new ExtractFeaturesRequest(), cancellationToken)
                : await featureService.GetFragmentFeaturesAsync(userId, frag.Id, feat.FeatureVersion, cancellationToken);

            inputs.Add(new AiAnalyzeContentFragmentItem(
                frag.Id.ToString(),
                frag.FragmentCode,
                frag.ImageStorageKey,
                frag.MaskStorageKey,
                frag.Width ?? frag.SourceWidth,
                frag.Height ?? frag.SourceHeight,
                detail.Visual,
                detail.Geometry,
                detail.Ocr));
        }

        var aiResult = await aiClient.AnalyzeContentAsync(
            new AiAnalyzeContentCommand(inputs, request.ScanDegradedRegions),
            cancellationToken);

        return new ContentIntelligenceDto(
            aiResult.AlgorithmVersion,
            projectId,
            pageId,
            aiResult.DocumentTypeSuggestion,
            aiResult.TableStructure,
            aiResult.DiagramContinuity,
            aiResult.DegradedRegions,
            aiResult.ReviewRecommended,
            aiResult.OcrScriptSummary,
            aiResult.ProcessingMs);
    }

    public async Task<RestoredVersionResponse> ApplyOptInRestorationAsync(
        Guid userId,
        Guid versionId,
        ApplyRestorationRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureVersionOwnerAsync(versionId, userId, cancellationToken);

        var settings = request.Settings ?? new RestorationSettingsDto();
        if (!settings.EnableRestoration || !settings.ExplicitUserConsent)
        {
            throw new DomainValidationException(
                "Explicit user consent (enableRestoration=true and explicitUserConsent=true) is required before generating a restored derivative.");
        }

        var baseVersion = await dbContext.ReconstructionVersions
            .AsNoTracking()
            .Include(v => v.Job)
            .ThenInclude(j => j.Page)
            .Include(v => v.Placements)
            .SingleOrDefaultAsync(v => v.Id == versionId, cancellationToken)
            ?? throw new NotFoundException("ReconstructionVersion", versionId);

        var page = baseVersion.Job.Page;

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
                    var detail = await solverService.GetVersionDetailAsync(userId, existingVersion.Id, cancellationToken);
                    if (detail.Restoration is not null)
                    {
                        return new RestoredVersionResponse(
                            detail.Restoration.SourceVersionId ?? versionId,
                            detail,
                            detail.Restoration);
                    }
                }
            }
        }

        // Guarantee an immutable original composite exists first without mutating anything.
        var authoritativeSource = baseVersion;
        if (string.IsNullOrWhiteSpace(authoritativeSource.OriginalOutputStorageKey))
        {
            var rendered = await renderService.RenderVersionAsync(
                userId, versionId, new RenderOriginalRequest(), cancellationToken);
            authoritativeSource = await dbContext.ReconstructionVersions
                .AsNoTracking()
                .Include(v => v.Job)
                .ThenInclude(j => j.Page)
                .Include(v => v.Placements)
                .SingleAsync(v => v.Id == rendered.RenderedVersion.VersionId, cancellationToken);
        }

        var sourceMeta = JsonSerializer.Deserialize<StoredVersionMetadata>(authoritativeSource.MetadataJson, CamelJson)
            ?? throw new DomainValidationException("Source reconstruction metadata is invalid.");

        var startedAt = timeProvider.GetUtcNow();
        var job = new ReconstructionJob
        {
            Id = Guid.NewGuid(),
            PageId = page.Id,
            JobType = "opt_in_restoration",
            Status = JobStatus.Processing,
            ProgressPercent = 30,
            CurrentStage = "opt_in_restoration_derivative",
            ConfigJson = JsonSerializer.Serialize(new { sourceVersionId = authoritativeSource.Id, settings }, CamelJson),
            AlgorithmVersion = CurrentRestorationVersion,
            IdempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey) ? null : request.IdempotencyKey.Trim(),
            CorrelationId = correlationIdAccessor.CorrelationId,
            StartedAt = startedAt,
            CreatedAt = startedAt
        };
        dbContext.ReconstructionJobs.Add(job);
        await dbContext.SaveChangesAsync(cancellationToken);

        var targetVersionId = Guid.NewGuid();
        AiApplyRestorationResult aiResult;
        try
        {
            aiResult = await aiClient.ApplyRestorationAsync(
                new AiApplyRestorationCommand(
                    page.ProjectId.ToString(),
                    page.Id.ToString(),
                    authoritativeSource.Id.ToString(),
                    targetVersionId.ToString(),
                    authoritativeSource.OriginalOutputStorageKey!,
                    settings),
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

        var rep = aiResult.Report;
        var restorationDto = new RestorationDerivativeReportDto(
            authoritativeSource.Id,
            rep.AlgorithmVersion,
            rep.OutputLabel,
            aiResult.RestorationOutputStorageKey,
            aiResult.RestorationMaskStorageKey,
            rep.SourceOriginalSha256,
            rep.RestoredSha256,
            rep.MaskSha256,
            rep.ExplicitConsentRecorded,
            rep.PreservedOriginalUnmodified,
            rep.GeneratedRegions,
            rep.GeneratedPixelCount,
            rep.GeneratedAreaRatio,
            rep.Settings,
            rep.ProcessingMs);

        var completedAt = timeProvider.GetUtcNow();
        var nextMeta = sourceMeta with { RestorationReport = restorationDto };
        var newVersion = new ReconstructionVersion
        {
            Id = targetVersionId,
            JobId = job.Id,
            VersionNumber = maxVersion + 1,
            OriginalOutputStorageKey = authoritativeSource.OriginalOutputStorageKey,
            EnhancedOutputStorageKey = aiResult.RestorationOutputStorageKey,
            MetadataJson = JsonSerializer.Serialize(nextMeta, CamelJson),
            CreatedAt = completedAt,
            CreatedByUserId = userId
        };
        dbContext.ReconstructionVersions.Add(newVersion);

        foreach (var p in authoritativeSource.Placements)
        {
            dbContext.FragmentPlacements.Add(new FragmentPlacement
            {
                Id = Guid.NewGuid(),
                VersionId = newVersion.Id,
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

        job.Status = JobStatus.Completed;
        job.ProgressPercent = 100;
        job.CurrentStage = "completed";
        job.CompletedAt = completedAt;

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = page.ProjectId,
            Action = "reconstruction.opt_in_restoration_created",
            EntityType = "ReconstructionVersion",
            EntityId = newVersion.Id,
            MetadataJson = JsonSerializer.Serialize(new
            {
                sourceVersionId = authoritativeSource.Id,
                newVersion.VersionNumber,
                rep.RestoredSha256,
                rep.MaskSha256,
                rep.GeneratedPixelCount,
                regionCount = rep.GeneratedRegions.Count
            }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = completedAt
        });

        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Generated opt-in restored derivative Version {VersionNumber} ({VersionId}) from original {SourceId}: regions={Regions}, pixels={Pixels}",
            newVersion.VersionNumber,
            newVersion.Id,
            authoritativeSource.Id,
            rep.GeneratedRegions.Count,
            rep.GeneratedPixelCount);

        var updatedDetail = await solverService.GetVersionDetailAsync(userId, newVersion.Id, cancellationToken);
        return new RestoredVersionResponse(authoritativeSource.Id, updatedDetail, restorationDto);
    }

    public async Task<(Stream Content, string ContentType, string FileName)> OpenRestorationImageStreamAsync(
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
        var key = meta?.RestorationReport?.RestorationOutputStorageKey;
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new NotFoundException("RestoredDerivativeImage", versionId);
        }

        var stream = await objectStorage.GetObjectAsync(key, cancellationToken);
        return (stream, "image/png", $"reconstruction_v{version.VersionNumber}_restored_derivative.png");
    }

    public async Task<(Stream Content, string ContentType, string FileName)> OpenRestorationMaskStreamAsync(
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
        var key = meta?.RestorationReport?.RestorationMaskStorageKey;
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new NotFoundException("RestoredDerivativeMask", versionId);
        }

        var stream = await objectStorage.GetObjectAsync(key, cancellationToken);
        return (stream, "image/png", $"reconstruction_v{version.VersionNumber}_restoration_mask.png");
    }

    public Task<OcrLanguageEvaluationReportDto> GetOcrLanguageEvaluationAsync(CancellationToken cancellationToken) =>
        aiClient.GetOcrLanguageEvaluationAsync(cancellationToken);
}
