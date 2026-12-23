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

public sealed class EnhancementService(
    PaperRebuildDbContext dbContext,
    IResourceOwnershipService ownershipService,
    IOriginalRenderService renderService,
    IReconstructionSolverService solverService,
    IAiEnhancementExportClient aiClient,
    IObjectStorageService objectStorage,
    ICorrelationIdAccessor correlationIdAccessor,
    TimeProvider timeProvider,
    ILogger<EnhancementService> logger) : IEnhancementService
{
    private const string CurrentEnhancementVersion = "1.0.0";
    private static readonly JsonSerializerOptions CamelJson = ReconstructionVersionMapper.CamelJson;

    public async Task<EnhancedVersionResponse> EnhanceVersionAsync(
        Guid userId,
        Guid versionId,
        EnhanceVersionRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureVersionOwnerAsync(versionId, userId, cancellationToken);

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
                    if (detail.Enhancement is not null)
                    {
                        return new EnhancedVersionResponse(
                            detail.Enhancement.SourceVersionId ?? versionId,
                            detail,
                            detail.Enhancement);
                    }
                }
            }
        }

        // Ensure an immutable original-pixel render exists as authoritative source without mutating anything.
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

        var settings = request.Settings ?? new EnhancementSettingsDto();
        var startedAt = timeProvider.GetUtcNow();
        var job = new ReconstructionJob
        {
            Id = Guid.NewGuid(),
            PageId = page.Id,
            JobType = "enhancement",
            Status = JobStatus.Processing,
            ProgressPercent = 25,
            CurrentStage = settings.EnableAiFill ? "conventional_enhance_and_ai_fill" : "conventional_enhancement",
            ConfigJson = JsonSerializer.Serialize(new { sourceVersionId = authoritativeSource.Id, settings }, CamelJson),
            AlgorithmVersion = CurrentEnhancementVersion,
            IdempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey) ? null : request.IdempotencyKey.Trim(),
            CorrelationId = correlationIdAccessor.CorrelationId,
            StartedAt = startedAt,
            CreatedAt = startedAt
        };
        dbContext.ReconstructionJobs.Add(job);
        await dbContext.SaveChangesAsync(cancellationToken);

        var targetVersionId = Guid.NewGuid();
        var compositeSourceKey = request.UseSeamlessComposite && !string.IsNullOrWhiteSpace(sourceMeta.RenderReport?.SeamlessOutputStorageKey)
            ? sourceMeta.RenderReport.SeamlessOutputStorageKey
            : null;
        AiEnhanceVersionResult aiResult;
        try
        {
            aiResult = await aiClient.EnhanceAsync(
                new AiEnhanceVersionCommand(
                    page.ProjectId.ToString(),
                    page.Id.ToString(),
                    authoritativeSource.Id.ToString(),
                    targetVersionId.ToString(),
                    authoritativeSource.OriginalOutputStorageKey!,
                    settings,
                    compositeSourceKey),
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
        var enhDto = new EnhancementReportDto(
            authoritativeSource.Id,
            rep.EnhancementVersion,
            rep.OutputLabel,
            aiResult.EnhancedOutputStorageKey,
            rep.SourceOriginalSha256,
            rep.EnhancedSha256,
            rep.AiFillEnabled,
            rep.AiFillOutputLabel,
            aiResult.AiFillOutputStorageKey,
            rep.AiFillSha256,
            rep.GeneratedRegions,
            rep.GeneratedPixelCount,
            rep.GeneratedAreaRatio,
            rep.Settings,
            rep.ProcessingMs,
            rep.RuledLinesRestoredCount);

        var completedAt = timeProvider.GetUtcNow();
        var nextMeta = sourceMeta with { EnhancementReport = enhDto };
        var newVersion = new ReconstructionVersion
        {
            Id = targetVersionId,
            JobId = job.Id,
            VersionNumber = maxVersion + 1,
            OriginalOutputStorageKey = authoritativeSource.OriginalOutputStorageKey,
            EnhancedOutputStorageKey = aiResult.EnhancedOutputStorageKey,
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
            Action = rep.AiFillEnabled ? "reconstruction.enhanced_with_ai_fill" : "reconstruction.enhanced",
            EntityType = "ReconstructionVersion",
            EntityId = newVersion.Id,
            MetadataJson = JsonSerializer.Serialize(new
            {
                sourceVersionId = authoritativeSource.Id,
                newVersion.VersionNumber,
                rep.EnhancedSha256,
                rep.AiFillEnabled,
                rep.GeneratedPixelCount
            }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = completedAt
        });

        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Generated enhanced derivative Version {VersionNumber} ({VersionId}) linked to original {SourceId} (aiFill={AiFill})",
            newVersion.VersionNumber,
            newVersion.Id,
            authoritativeSource.Id,
            rep.AiFillEnabled);

        var updatedDetail = await solverService.GetVersionDetailAsync(userId, newVersion.Id, cancellationToken);
        return new EnhancedVersionResponse(authoritativeSource.Id, updatedDetail, enhDto);
    }

    public async Task<(Stream Content, string ContentType, string FileName)> OpenEnhancedImageStreamAsync(
        Guid userId,
        Guid versionId,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureVersionOwnerAsync(versionId, userId, cancellationToken);

        var version = await dbContext.ReconstructionVersions
            .AsNoTracking()
            .SingleOrDefaultAsync(v => v.Id == versionId, cancellationToken)
            ?? throw new NotFoundException("ReconstructionVersion", versionId);

        if (string.IsNullOrWhiteSpace(version.EnhancedOutputStorageKey))
        {
            throw new NotFoundException("EnhancedReconstructionImage", versionId);
        }

        var stream = await objectStorage.GetObjectAsync(version.EnhancedOutputStorageKey, cancellationToken);
        return (stream, "image/png", $"reconstruction_v{version.VersionNumber}_enhanced.png");
    }

    public async Task<(Stream Content, string ContentType, string FileName)> OpenAiFillImageStreamAsync(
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
        var key = meta?.EnhancementReport?.AiFillOutputStorageKey;
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new NotFoundException("AiFillReconstructionImage", versionId);
        }

        var stream = await objectStorage.GetObjectAsync(key, cancellationToken);
        return (stream, "image/png", $"reconstruction_v{version.VersionNumber}_ai_fill.png");
    }
}
