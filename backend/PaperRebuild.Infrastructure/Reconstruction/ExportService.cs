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

public sealed class ExportService(
    PaperRebuildDbContext dbContext,
    IResourceOwnershipService ownershipService,
    IOriginalRenderService renderService,
    IAiEnhancementExportClient aiClient,
    IObjectStorageService objectStorage,
    ICorrelationIdAccessor correlationIdAccessor,
    TimeProvider timeProvider,
    ILogger<ExportService> logger) : IExportService
{
    private const string CurrentExportVersion = "1.0.0";
    private static readonly JsonSerializerOptions CamelJson = ReconstructionVersionMapper.CamelJson;

    private sealed record StoredExportSettings(
        CreateExportRequest Request,
        string OutputLabel,
        IReadOnlyList<ExportPageProvenanceDto> Pages);

    public async Task<ExportedFileDetailDto> CreateExportAsync(
        Guid userId,
        Guid projectId,
        CreateExportRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureProjectOwnerAsync(projectId, userId, cancellationToken);

        if (!string.IsNullOrWhiteSpace(request.IdempotencyKey))
        {
            var existingJob = await dbContext.ReconstructionJobs
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    j => j.Page.ProjectId == projectId &&
                         j.JobType == "export" &&
                         j.IdempotencyKey == request.IdempotencyKey.Trim(),
                    cancellationToken);

            if (existingJob is not null)
            {
                var existingExport = await dbContext.ExportedFiles
                    .AsNoTracking()
                    .Include(e => e.Job)
                    .FirstOrDefaultAsync(e => e.JobId == existingJob.Id, cancellationToken);
                if (existingExport is not null && existingExport.Status == JobStatus.Completed)
                {
                    return MapExportDto(existingExport);
                }
            }
        }

        var orderedVersions = await ResolveOrderedVersionsAsync(userId, projectId, request, cancellationToken);
        var primaryVersion = orderedVersions[0].Version;
        var primaryPageId = orderedVersions[0].Page.Id;

        var exportId = Guid.NewGuid();
        var startedAt = timeProvider.GetUtcNow();

        var job = new ReconstructionJob
        {
            Id = Guid.NewGuid(),
            PageId = primaryPageId,
            JobType = "export",
            Status = JobStatus.Processing,
            ProgressPercent = 25,
            CurrentStage = $"exporting_{request.Format.ToString().ToLowerInvariant()}",
            ConfigJson = JsonSerializer.Serialize(request, CamelJson),
            AlgorithmVersion = CurrentExportVersion,
            IdempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey) ? null : request.IdempotencyKey.Trim(),
            CorrelationId = correlationIdAccessor.CorrelationId,
            StartedAt = startedAt,
            CreatedAt = startedAt
        };
        dbContext.ReconstructionJobs.Add(job);

        var outputLabel = request.OutputType switch
        {
            ExportOutputType.Enhanced => "Enhanced derivative",
            ExportOutputType.AiFill => "AI-generated fill derivative",
            _ => "Original reconstruction"
        };

        var exported = new ExportedFile
        {
            Id = exportId,
            ProjectId = projectId,
            VersionId = primaryVersion.Id,
            JobId = job.Id,
            Format = request.Format,
            OutputType = request.OutputType,
            Status = JobStatus.Processing,
            StorageKey = string.Empty,
            FileName = string.Empty,
            ContentType = "application/octet-stream",
            FileSizeBytes = 0,
            SettingsJson = JsonSerializer.Serialize(new StoredExportSettings(request, outputLabel, []), CamelJson),
            CreatedAt = startedAt
        };
        dbContext.ExportedFiles.Add(exported);
        await dbContext.SaveChangesAsync(cancellationToken);

        return await ExecuteExportAsync(userId, exported, job, request, orderedVersions, cancellationToken);
    }

    public async Task<IReadOnlyList<ExportedFileDetailDto>> ListProjectExportsAsync(
        Guid userId,
        Guid projectId,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureProjectOwnerAsync(projectId, userId, cancellationToken);

        var exports = await dbContext.ExportedFiles
            .AsNoTracking()
            .Include(e => e.Job)
            .Where(e => e.ProjectId == projectId)
            .OrderByDescending(e => e.CreatedAt)
            .ToListAsync(cancellationToken);

        return exports.Select(MapExportDto).ToList();
    }

    public async Task<ExportedFileDetailDto> GetExportDetailAsync(
        Guid userId,
        Guid exportId,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureExportOwnerAsync(exportId, userId, cancellationToken);

        var exported = await dbContext.ExportedFiles
            .AsNoTracking()
            .Include(e => e.Job)
            .SingleOrDefaultAsync(e => e.Id == exportId, cancellationToken)
            ?? throw new NotFoundException("ExportedFile", exportId);

        return MapExportDto(exported);
    }

    public async Task<ExportedFileDetailDto> RetryExportAsync(
        Guid userId,
        Guid exportId,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureExportOwnerAsync(exportId, userId, cancellationToken);

        var exported = await dbContext.ExportedFiles
            .Include(e => e.Job)
            .SingleOrDefaultAsync(e => e.Id == exportId, cancellationToken)
            ?? throw new NotFoundException("ExportedFile", exportId);

        var stored = DeserializeExportSettings(exported.SettingsJson);
        var orderedVersions = await ResolveOrderedVersionsAsync(
            userId, exported.ProjectId, stored.Request, cancellationToken);

        var job = exported.Job ?? new ReconstructionJob
        {
            Id = Guid.NewGuid(),
            PageId = orderedVersions[0].Page.Id,
            JobType = "export",
            AlgorithmVersion = CurrentExportVersion,
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = timeProvider.GetUtcNow()
        };
        if (exported.Job is null)
        {
            dbContext.ReconstructionJobs.Add(job);
            exported.JobId = job.Id;
        }

        job.Status = JobStatus.Processing;
        job.RetryCount += 1;
        job.ProgressPercent = 25;
        job.ErrorCode = null;
        job.ErrorMessage = null;
        exported.Status = JobStatus.Processing;
        exported.ErrorMessage = null;
        await dbContext.SaveChangesAsync(cancellationToken);

        return await ExecuteExportAsync(userId, exported, job, stored.Request, orderedVersions, cancellationToken);
    }

    public async Task<(Stream Content, string ContentType, string FileName)> OpenExportDownloadStreamAsync(
        Guid userId,
        Guid exportId,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureExportOwnerAsync(exportId, userId, cancellationToken);

        var exported = await dbContext.ExportedFiles
            .AsNoTracking()
            .SingleOrDefaultAsync(e => e.Id == exportId, cancellationToken)
            ?? throw new NotFoundException("ExportedFile", exportId);

        if (string.IsNullOrWhiteSpace(exported.StorageKey))
        {
            throw new DomainValidationException($"Export '{exportId}' does not have a generated file yet.");
        }

        var stream = await objectStorage.GetObjectAsync(exported.StorageKey, cancellationToken);
        return (stream, exported.ContentType, string.IsNullOrWhiteSpace(exported.FileName) ? "export.bin" : exported.FileName);
    }

    private async Task<ExportedFileDetailDto> ExecuteExportAsync(
        Guid userId,
        ExportedFile exported,
        ReconstructionJob job,
        CreateExportRequest request,
        IReadOnlyList<(DocumentPage Page, ReconstructionVersion Version, string ImageKey)> orderedVersions,
        CancellationToken cancellationToken)
    {
        var pagePayloads = orderedVersions.Select((item, idx) =>
        {
            var meta = JsonSerializer.Deserialize<StoredVersionMetadata>(item.Version.MetadataJson, CamelJson);
            var boxes = item.Version.Placements
                .OrderBy(p => p.Fragment.FragmentCode)
                .Select(p =>
                {
                    var fw = Math.Max(1, p.Fragment.Width ?? p.Fragment.SourceWidth);
                    var fh = Math.Max(1, p.Fragment.Height ?? p.Fragment.SourceHeight);
                    return new AiFragmentOverlayBoxPayload(
                        p.Fragment.FragmentCode,
                        (int)Math.Round(p.X),
                        (int)Math.Round(p.Y),
                        (int)Math.Round(fw * p.Scale),
                        (int)Math.Round(fh * p.Scale),
                        p.Confidence ?? 1.0,
                        p.IsLocked);
                })
                .ToList();

            var pageNum = request.PageVersionIds is { Count: > 0 } ? idx + 1 : item.Page.PageNumber;
            return new AiExportPageInputPayload(
                item.Page.Id.ToString(),
                pageNum,
                item.Version.Id.ToString(),
                item.Version.VersionNumber,
                item.ImageKey,
                ToPythonOutputType(request.OutputType),
                boxes);
        }).ToList();

        var normalizedPageSize = (request.PageSize ?? "original").Trim().ToLowerInvariant();
        if (normalizedPageSize is not ("original" or "a4" or "letter"))
        {
            normalizedPageSize = "original";
        }

        var aiSettings = new AiExportSettingsPayload(
            request.Format.ToString().ToLowerInvariant(),
            ToPythonOutputType(request.OutputType),
            normalizedPageSize,
            Math.Clamp(request.Dpi, 72, 600),
            Math.Clamp(request.JpgQuality, 50, 100),
            request.JpgBackgroundRgb is { Count: 3 } ? request.JpgBackgroundRgb : [255, 255, 255],
            request.IncludeBoundaries,
            request.IncludeConfidence,
            request.IncludeGaps);

        AiGenerateExportResult aiResult;
        try
        {
            aiResult = await aiClient.GenerateExportAsync(
                new AiGenerateExportCommand(
                    exported.ProjectId.ToString(),
                    exported.Id.ToString(),
                    pagePayloads,
                    aiSettings),
                cancellationToken);
        }
        catch (DomainException ex)
        {
            var failAt = timeProvider.GetUtcNow();
            job.Status = JobStatus.Failed;
            job.ErrorCode = ex.ErrorCode;
            job.ErrorMessage = ex.Message;
            job.CompletedAt = failAt;
            exported.Status = JobStatus.Failed;
            exported.ErrorMessage = ex.Message;
            await dbContext.SaveChangesAsync(cancellationToken);
            throw;
        }

        var completedAt = timeProvider.GetUtcNow();
        exported.StorageKey = aiResult.OutputStorageKey;
        exported.FileName = aiResult.FileName;
        exported.ContentType = aiResult.ContentType;
        exported.FileSizeBytes = aiResult.FileSizeBytes;
        exported.Sha256Hash = aiResult.FileSha256;
        exported.Status = JobStatus.Completed;
        exported.ErrorMessage = null;
        exported.SettingsJson = JsonSerializer.Serialize(
            new StoredExportSettings(request, aiResult.OutputLabel, aiResult.Pages),
            CamelJson);

        job.Status = JobStatus.Completed;
        job.ProgressPercent = 100;
        job.CurrentStage = "completed";
        job.CompletedAt = completedAt;

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = exported.ProjectId,
            Action = "project.exported",
            EntityType = "ExportedFile",
            EntityId = exported.Id,
            MetadataJson = JsonSerializer.Serialize(new
            {
                exported.Id,
                exported.Format,
                exported.OutputType,
                aiResult.OutputLabel,
                exported.VersionId,
                aiResult.PageCount,
                exported.FileSizeBytes,
                exported.Sha256Hash
            }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = completedAt
        });

        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Generated export {ExportId} for project {ProjectId}: format={Format} type={OutputType} pages={Pages} sha={Sha}",
            exported.Id,
            exported.ProjectId,
            exported.Format,
            exported.OutputType,
            aiResult.PageCount,
            exported.Sha256Hash?[..Math.Min(12, exported.Sha256Hash.Length)]);

        return MapExportDto(exported);
    }

    private async Task<List<(DocumentPage Page, ReconstructionVersion Version, string ImageKey)>> ResolveOrderedVersionsAsync(
        Guid userId,
        Guid projectId,
        CreateExportRequest request,
        CancellationToken cancellationToken)
    {
        var results = new List<(DocumentPage, ReconstructionVersion, string)>();

        if (request.PageVersionIds is { Count: > 0 })
        {
            var versions = await dbContext.ReconstructionVersions
                .Include(v => v.Job)
                .ThenInclude(j => j.Page)
                .Include(v => v.Placements)
                .ThenInclude(p => p.Fragment)
                .Where(v => request.PageVersionIds.Contains(v.Id))
                .ToDictionaryAsync(v => v.Id, cancellationToken);

            foreach (var vid in request.PageVersionIds)
            {
                if (!versions.TryGetValue(vid, out var ver) || ver.Job.Page.ProjectId != projectId)
                {
                    throw new DomainValidationException(
                        $"Reconstruction version '{vid}' does not belong to project '{projectId}'.");
                }
                var (resolvedVer, imgKey) = await ResolveDerivativeKeyAsync(userId, ver, request.OutputType, cancellationToken);
                results.Add((ver.Job.Page, resolvedVer, imgKey));
            }
            return results;
        }

        // Default: collect latest reconstruction version per project page ordered deterministically by PageNumber
        var pages = await dbContext.DocumentPages
            .AsNoTracking()
            .Where(p => p.ProjectId == projectId)
            .OrderBy(p => p.PageNumber)
            .ToListAsync(cancellationToken);

        foreach (var page in pages)
        {
            var latestVer = await dbContext.ReconstructionVersions
                .Include(v => v.Job)
                .ThenInclude(j => j.Page)
                .Include(v => v.Placements)
                .ThenInclude(p => p.Fragment)
                .Where(v => v.Job.PageId == page.Id)
                .OrderByDescending(v => v.VersionNumber)
                .ThenByDescending(v => v.CreatedAt)
                .FirstOrDefaultAsync(cancellationToken);

            if (latestVer is null)
            {
                continue;
            }
            var (resolvedVer, imgKey) = await ResolveDerivativeKeyAsync(userId, latestVer, request.OutputType, cancellationToken);
            results.Add((page, resolvedVer, imgKey));
        }

        if (results.Count == 0)
        {
            throw new DomainValidationException("No reconstruction versions are available to export in this project.");
        }

        return results;
    }

    private async Task<(ReconstructionVersion Version, string ImageKey)> ResolveDerivativeKeyAsync(
        Guid userId,
        ReconstructionVersion version,
        ExportOutputType outputType,
        CancellationToken cancellationToken)
    {
        if (outputType == ExportOutputType.Original)
        {
            if (!string.IsNullOrWhiteSpace(version.OriginalOutputStorageKey))
            {
                return (version, version.OriginalOutputStorageKey);
            }

            if (version.Placements.Count == 0)
            {
                throw new DomainValidationException(
                    $"Version v{version.VersionNumber} has no placed fragments to render original output.");
            }

            // Auto-render authoritative original PNG cleanly as a new immutable version if unrendered so far
            var rendered = await renderService.RenderVersionAsync(
                userId, version.Id, new RenderOriginalRequest(), cancellationToken);
            var hydrated = await dbContext.ReconstructionVersions
                .Include(v => v.Job)
                .ThenInclude(j => j.Page)
                .Include(v => v.Placements)
                .ThenInclude(p => p.Fragment)
                .SingleAsync(v => v.Id == rendered.RenderedVersion.VersionId, cancellationToken);
            return (hydrated, hydrated.OriginalOutputStorageKey!);
        }

        if (outputType == ExportOutputType.Enhanced)
        {
            if (string.IsNullOrWhiteSpace(version.EnhancedOutputStorageKey))
            {
                throw new DomainValidationException(
                    $"Version v{version.VersionNumber} has no Enhanced derivative yet. Generate enhancement first or export Original.");
            }
            return (version, version.EnhancedOutputStorageKey);
        }

        // ExportOutputType.AiFill — must have been explicitly opted-in and generated
        var meta = JsonSerializer.Deserialize<StoredVersionMetadata>(version.MetadataJson, CamelJson);
        var aiKey = meta?.EnhancementReport?.AiFillOutputStorageKey;
        if (string.IsNullOrWhiteSpace(aiKey) || meta?.EnhancementReport?.AiFillEnabled != true)
        {
            throw new DomainValidationException(
                $"Version v{version.VersionNumber} has no opt-in AI-generated fill derivative. Enable AI Fill during enhancement before exporting AI Fill.");
        }
        return (version, aiKey);
    }

    private static string ToPythonOutputType(ExportOutputType type) => type switch
    {
        ExportOutputType.Enhanced => "enhanced",
        ExportOutputType.AiFill => "ai_fill",
        _ => "original"
    };

    private StoredExportSettings DeserializeExportSettings(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<StoredExportSettings>(json, CamelJson)
                ?? new StoredExportSettings(new CreateExportRequest(ExportFormat.Png), "Original reconstruction", []);
        }
        catch
        {
            return new StoredExportSettings(new CreateExportRequest(ExportFormat.Png), "Original reconstruction", []);
        }
    }

    private ExportedFileDetailDto MapExportDto(ExportedFile entity)
    {
        var stored = DeserializeExportSettings(entity.SettingsJson);
        return new ExportedFileDetailDto(
            entity.Id,
            entity.ProjectId,
            entity.VersionId,
            entity.JobId,
            entity.Format,
            entity.OutputType,
            stored.OutputLabel,
            entity.Status,
            entity.Job?.ProgressPercent ?? (entity.Status == JobStatus.Completed ? 100 : 0),
            entity.FileName,
            entity.ContentType,
            entity.FileSizeBytes,
            entity.Sha256Hash,
            stored.Pages.Count,
            stored.Pages,
            entity.ErrorMessage,
            entity.CreatedAt);
    }
}
