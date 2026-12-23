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

public sealed class ReconstructionEditorService(
    PaperRebuildDbContext dbContext,
    IResourceOwnershipService ownershipService,
    IReconstructionSolverService solverService,
    ICorrelationIdAccessor correlationIdAccessor,
    TimeProvider timeProvider,
    ILogger<ReconstructionEditorService> logger) : IReconstructionEditorService
{
    private const string EditorAlgorithmVersion = "manual-editor-1.0.0";
    private static readonly JsonSerializerOptions CamelJson = ReconstructionVersionMapper.CamelJson;

    public async Task<ReconstructionVersionDetailDto> SaveManualVersionAsync(
        Guid userId,
        Guid baseVersionId,
        SaveManualReconstructionRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureVersionOwnerAsync(baseVersionId, userId, cancellationToken);

        var baseVersion = await dbContext.ReconstructionVersions
            .AsNoTracking()
            .Include(v => v.Job)
            .ThenInclude(j => j.Page)
            .ThenInclude(p => p.Project)
            .Include(v => v.Placements)
            .SingleOrDefaultAsync(v => v.Id == baseVersionId, cancellationToken)
            ?? throw new NotFoundException("ReconstructionVersion", baseVersionId);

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
                    return await solverService.GetVersionDetailAsync(userId, existingVersion.Id, cancellationToken);
                }
            }
        }

        var maxVersion = await dbContext.ReconstructionVersions
            .Where(v => v.Job.PageId == page.Id)
            .MaxAsync(v => (int?)v.VersionNumber, cancellationToken) ?? 0;

        if (request.ExpectedLatestVersionNumber.HasValue &&
            request.ExpectedLatestVersionNumber.Value != maxVersion)
        {
            throw new ConflictException(
                $"Version conflict: page already has Version {maxVersion}, but your editor expected Version {request.ExpectedLatestVersionNumber.Value}. Reload or review latest changes before saving.");
        }

        var pageFragments = await dbContext.Fragments
            .AsNoTracking()
            .Where(f => f.PageId == page.Id && !f.IsDeleted)
            .OrderBy(f => f.FragmentCode)
            .ToDictionaryAsync(f => f.Id, cancellationToken);

        var seenIds = new HashSet<Guid>();
        foreach (var item in request.Placements)
        {
            if (!pageFragments.ContainsKey(item.FragmentId))
            {
                throw new DomainValidationException(
                    $"Fragment '{item.FragmentId}' does not belong to page '{page.Id}'.");
            }
            if (!seenIds.Add(item.FragmentId))
            {
                throw new DomainValidationException(
                    $"Duplicate placement submitted for fragment '{item.FragmentId}'.");
            }
        }

        var baseMeta = JsonSerializer.Deserialize<StoredVersionMetadata>(baseVersion.MetadataJson, CamelJson)
            ?? throw new DomainValidationException("Base reconstruction metadata is invalid.");
        var basePlacementsMap = baseVersion.Placements.ToDictionary(p => p.FragmentId);

        var now = timeProvider.GetUtcNow();
        var job = new ReconstructionJob
        {
            Id = Guid.NewGuid(),
            PageId = page.Id,
            JobType = request.IsAutosave ? "manual_autosave" : "manual_edit",
            Status = JobStatus.Completed,
            ProgressPercent = 100,
            CurrentStage = "completed",
            ConfigJson = JsonSerializer.Serialize(new
            {
                baseVersionId,
                request.IsAutosave,
                request.Notes,
                placedCount = request.Placements.Count
            }, CamelJson),
            AlgorithmVersion = EditorAlgorithmVersion,
            IdempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey) ? null : request.IdempotencyKey.Trim(),
            CorrelationId = correlationIdAccessor.CorrelationId,
            StartedAt = now,
            CompletedAt = now,
            CreatedAt = now
        };
        dbContext.ReconstructionJobs.Add(job);

        var nextPlacementMeta = new Dictionary<Guid, StoredPlacementMeta>();
        var newVersion = new ReconstructionVersion
        {
            Id = Guid.NewGuid(),
            JobId = job.Id,
            VersionNumber = maxVersion + 1,
            CreatedAt = now,
            CreatedByUserId = userId
        };
        dbContext.ReconstructionVersions.Add(newVersion);

        double minX = 0, minY = 0, maxX = 0, maxY = 0;
        var hasBox = false;
        var lockedCount = 0;

        foreach (var item in request.Placements)
        {
            var frag = pageFragments[item.FragmentId];
            basePlacementsMap.TryGetValue(item.FragmentId, out var prev);
            baseMeta.PlacementMeta.TryGetValue(item.FragmentId, out var prevMeta);

            var unchangedAuto = prev is not null &&
                prev.PlacementSource == PlacementSource.Automatic &&
                Math.Abs(prev.X - item.X) < 0.01 &&
                Math.Abs(prev.Y - item.Y) < 0.01 &&
                Math.Abs(prev.Rotation - item.Rotation) < 0.01 &&
                Math.Abs(prev.Scale - item.Scale) < 0.001 &&
                prev.IsLocked == item.IsLocked &&
                prev.IsVerified == item.IsVerified;

            var source = string.Equals(item.PlacementSource, "automatic", StringComparison.OrdinalIgnoreCase) && unchangedAuto
                ? PlacementSource.Automatic
                : (unchangedAuto ? PlacementSource.Automatic : PlacementSource.Manual);

            if (item.IsLocked)
            {
                lockedCount++;
            }

            dbContext.FragmentPlacements.Add(new FragmentPlacement
            {
                Id = Guid.NewGuid(),
                VersionId = newVersion.Id,
                FragmentId = item.FragmentId,
                X = Math.Round(item.X, 3),
                Y = Math.Round(item.Y, 3),
                Rotation = Math.Round(item.Rotation, 3),
                Scale = Math.Round(Math.Clamp(item.Scale, 0.1, 10.0), 4),
                Confidence = prev?.Confidence ?? 1.0,
                IsLocked = item.IsLocked,
                IsVerified = item.IsVerified,
                PlacementSource = source,
                CreatedAt = now
            });

            var reasons = item.IsVerified
                ? Array.Empty<string>()
                : (prevMeta?.ReviewReasons ?? []);
            nextPlacementMeta[item.FragmentId] = new StoredPlacementMeta(
                prevMeta?.ComponentId ?? "C01",
                !item.IsVerified && reasons.Count > 0,
                reasons);

            var fw = Math.Max(40, frag.Width ?? frag.SourceWidth);
            var fh = Math.Max(40, frag.Height ?? frag.SourceHeight);
            var fx1 = item.X + fw * Math.Max(0.1, item.Scale);
            var fy1 = item.Y + fh * Math.Max(0.1, item.Scale);
            if (!hasBox)
            {
                minX = Math.Min(0, item.X - 24);
                minY = Math.Min(0, item.Y - 24);
                maxX = fx1 + 24;
                maxY = fy1 + 24;
                hasBox = true;
            }
            else
            {
                minX = Math.Min(minX, item.X - 24);
                minY = Math.Min(minY, item.Y - 24);
                maxX = Math.Max(maxX, fx1 + 24);
                maxY = Math.Max(maxY, fy1 + 24);
            }
        }

        var unplaced = pageFragments.Values
            .Where(f => !seenIds.Contains(f.Id))
            .Select(f => new UnplacedFragmentDto(
                f.Id,
                f.FragmentCode,
                "unplaced_in_manual_editor",
                null,
                []))
            .ToList();

        var targetW = baseMeta.CanvasBounds.TargetPageWidth ?? page.Width ?? page.Project.DefaultPageWidth;
        var targetH = baseMeta.CanvasBounds.TargetPageHeight ?? page.Height ?? page.Project.DefaultPageHeight;
        var finalW = targetW.HasValue ? Math.Max(targetW.Value, maxX - minX) : Math.Max(200, maxX - minX);
        var finalH = targetH.HasValue ? Math.Max(targetH.Value, maxY - minY) : Math.Max(200, maxY - minY);
        var bounds = new CanvasBoundsDto(
            Math.Round(minX, 2),
            Math.Round(minY, 2),
            Math.Round(minX + finalW, 2),
            Math.Round(minY + finalH, 2),
            Math.Round(finalW, 2),
            Math.Round(finalH, 2),
            targetW.HasValue && targetH.HasValue,
            targetW,
            targetH,
            targetW.HasValue && targetH.HasValue && ((maxX - minX) > targetW.Value || (maxY - minY) > targetH.Value));

        var notesList = new List<string> { request.IsAutosave ? "manual_editor_autosave" : "manual_editor_save" };
        if (!string.IsNullOrWhiteSpace(request.Notes))
        {
            notesList.Add(request.Notes.Trim());
        }

        var diag = baseMeta.Diagnostics with
        {
            NodesTotal = pageFragments.Count,
            PlacedCount = request.Placements.Count,
            UnplacedCount = unplaced.Count,
            LockedAnchorCount = lockedCount,
            RequiresManualReview = unplaced.Count > 0,
            Notes = notesList
        };

        var nextMeta = baseMeta with
        {
            AlgorithmVersion = EditorAlgorithmVersion,
            CanvasBounds = bounds,
            Diagnostics = diag,
            PlacementMeta = nextPlacementMeta,
            UnplacedFragments = unplaced,
            RenderReport = null
        };
        newVersion.MetadataJson = JsonSerializer.Serialize(nextMeta, CamelJson);

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = page.ProjectId,
            Action = request.IsAutosave ? "reconstruction.manual_autosaved" : "reconstruction.manual_saved",
            EntityType = "ReconstructionVersion",
            EntityId = newVersion.Id,
            MetadataJson = JsonSerializer.Serialize(new
            {
                baseVersionId,
                newVersion.VersionNumber,
                placed = request.Placements.Count,
                unplaced = unplaced.Count,
                lockedCount,
                request.Notes
            }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Saved manual reconstruction version {VersionNumber} ({VersionId}) from {BaseId} (autosave={Autosave})",
            newVersion.VersionNumber,
            newVersion.Id,
            baseVersionId,
            request.IsAutosave);

        return await solverService.GetVersionDetailAsync(userId, newVersion.Id, cancellationToken);
    }

    public async Task<ReconstructionVersionDetailDto> RestoreVersionAsync(
        Guid userId,
        Guid sourceVersionId,
        RestoreVersionRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureVersionOwnerAsync(sourceVersionId, userId, cancellationToken);

        var source = await dbContext.ReconstructionVersions
            .AsNoTracking()
            .Include(v => v.Job)
            .ThenInclude(j => j.Page)
            .Include(v => v.Placements)
            .SingleOrDefaultAsync(v => v.Id == sourceVersionId, cancellationToken)
            ?? throw new NotFoundException("ReconstructionVersion", sourceVersionId);

        var page = source.Job.Page;
        var maxVersion = await dbContext.ReconstructionVersions
            .Where(v => v.Job.PageId == page.Id)
            .MaxAsync(v => (int?)v.VersionNumber, cancellationToken) ?? 0;

        if (request.ExpectedLatestVersionNumber.HasValue &&
            request.ExpectedLatestVersionNumber.Value != maxVersion)
        {
            throw new ConflictException(
                $"Restore conflict: page currently has Version {maxVersion}, expected Version {request.ExpectedLatestVersionNumber.Value}.");
        }

        var now = timeProvider.GetUtcNow();
        var job = new ReconstructionJob
        {
            Id = Guid.NewGuid(),
            PageId = page.Id,
            JobType = "version_restore",
            Status = JobStatus.Completed,
            ProgressPercent = 100,
            CurrentStage = "completed",
            ConfigJson = JsonSerializer.Serialize(new { restoredFromVersionId = sourceVersionId, source.VersionNumber, request.Notes }, CamelJson),
            AlgorithmVersion = EditorAlgorithmVersion,
            CorrelationId = correlationIdAccessor.CorrelationId,
            StartedAt = now,
            CompletedAt = now,
            CreatedAt = now
        };
        dbContext.ReconstructionJobs.Add(job);

        var sourceMeta = JsonSerializer.Deserialize<StoredVersionMetadata>(source.MetadataJson, CamelJson)
            ?? throw new DomainValidationException("Source reconstruction metadata is invalid.");
        var restoredDiag = sourceMeta.Diagnostics with
        {
            Notes = [.. sourceMeta.Diagnostics.notesOrEmpty(), $"restored_from_version:{source.VersionNumber}"]
        };
        var restoredMeta = sourceMeta with { Diagnostics = restoredDiag };

        var restored = new ReconstructionVersion
        {
            Id = Guid.NewGuid(),
            JobId = job.Id,
            VersionNumber = maxVersion + 1,
            OriginalOutputStorageKey = source.OriginalOutputStorageKey,
            EnhancedOutputStorageKey = source.EnhancedOutputStorageKey,
            MetadataJson = JsonSerializer.Serialize(restoredMeta, CamelJson),
            CreatedAt = now,
            CreatedByUserId = userId
        };
        dbContext.ReconstructionVersions.Add(restored);

        foreach (var p in source.Placements)
        {
            dbContext.FragmentPlacements.Add(new FragmentPlacement
            {
                Id = Guid.NewGuid(),
                VersionId = restored.Id,
                FragmentId = p.FragmentId,
                X = p.X,
                Y = p.Y,
                Rotation = p.Rotation,
                Scale = p.Scale,
                Confidence = p.Confidence,
                IsLocked = p.IsLocked,
                IsVerified = p.IsVerified,
                PlacementSource = p.PlacementSource,
                CreatedAt = now
            });
        }

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = page.ProjectId,
            Action = "reconstruction.version_restored",
            EntityType = "ReconstructionVersion",
            EntityId = restored.Id,
            MetadataJson = JsonSerializer.Serialize(new
            {
                restoredFromVersionId = sourceVersionId,
                restoredFromVersionNumber = source.VersionNumber,
                restored.VersionNumber,
                request.Notes
            }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        return await solverService.GetVersionDetailAsync(userId, restored.Id, cancellationToken);
    }

    public async Task<ReconstructionVersionDiffDto> CompareVersionsAsync(
        Guid userId,
        Guid versionAId,
        Guid versionBId,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureVersionOwnerAsync(versionAId, userId, cancellationToken);
        await ownershipService.EnsureVersionOwnerAsync(versionBId, userId, cancellationToken);

        var verA = await dbContext.ReconstructionVersions
            .AsNoTracking()
            .Include(v => v.Job)
            .Include(v => v.Placements)
            .ThenInclude(p => p.Fragment)
            .SingleOrDefaultAsync(v => v.Id == versionAId, cancellationToken)
            ?? throw new NotFoundException("ReconstructionVersion", versionAId);

        var verB = await dbContext.ReconstructionVersions
            .AsNoTracking()
            .Include(v => v.Job)
            .Include(v => v.Placements)
            .ThenInclude(p => p.Fragment)
            .SingleOrDefaultAsync(v => v.Id == versionBId, cancellationToken)
            ?? throw new NotFoundException("ReconstructionVersion", versionBId);

        if (verA.Job.PageId != verB.Job.PageId)
        {
            throw new DomainValidationException("Cannot compare reconstruction versions belonging to different pages.");
        }

        var mapA = verA.Placements.ToDictionary(p => p.FragmentId);
        var mapB = verB.Placements.ToDictionary(p => p.FragmentId);
        var allIds = mapA.Keys.Union(mapB.Keys).ToList();

        var diffs = new List<PlacementDiffItemDto>();
        int added = 0, removed = 0, moved = 0, lockChanged = 0;

        foreach (var fid in allIds)
        {
            mapA.TryGetValue(fid, out var pa);
            mapB.TryGetValue(fid, out var pb);
            var code = (pb ?? pa)!.Fragment.FragmentCode;

            if (pa is null && pb is not null)
            {
                added++;
                diffs.Add(new PlacementDiffItemDto(
                    fid, code, "added", null, null, null, null, pb.X, pb.Y, pb.Rotation, pb.IsLocked,
                    pb.PlacementSource == PlacementSource.Manual ? "manual" : "automatic"));
            }
            else if (pa is not null && pb is null)
            {
                removed++;
                diffs.Add(new PlacementDiffItemDto(
                    fid, code, "removed", pa.X, pa.Y, pa.Rotation, pa.IsLocked, null, null, null, null,
                    pa.PlacementSource == PlacementSource.Manual ? "manual" : "automatic"));
            }
            else if (pa is not null && pb is not null)
            {
                var posMoved = Math.Abs(pa.X - pb.X) >= 0.1 || Math.Abs(pa.Y - pb.Y) >= 0.1 || Math.Abs(pa.Rotation - pb.Rotation) >= 0.1;
                var lockMod = pa.IsLocked != pb.IsLocked || pa.IsVerified != pb.IsVerified;
                if (posMoved || lockMod)
                {
                    if (posMoved) moved++;
                    if (lockMod) lockChanged++;
                    diffs.Add(new PlacementDiffItemDto(
                        fid, code, posMoved ? "moved" : "lock_or_review_changed",
                        pa.X, pa.Y, pa.Rotation, pa.IsLocked,
                        pb.X, pb.Y, pb.Rotation, pb.IsLocked,
                        pb.PlacementSource == PlacementSource.Manual ? "manual" : "automatic"));
                }
            }
        }

        return new ReconstructionVersionDiffDto(
            verA.Id,
            verB.Id,
            verA.VersionNumber,
            verB.VersionNumber,
            added,
            removed,
            moved,
            lockChanged,
            diffs.OrderBy(d => d.FragmentCode).ToList());
    }

    public async Task<ReconstructionVersionDetailDto> ReviewFragmentPlacementAsync(
        Guid userId,
        Guid versionId,
        Guid fragmentId,
        MarkPlacementReviewedRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureVersionOwnerAsync(versionId, userId, cancellationToken);

        var version = await dbContext.ReconstructionVersions
            .AsNoTracking()
            .Include(v => v.Job)
            .ThenInclude(j => j.Page)
            .Include(v => v.Placements)
            .SingleOrDefaultAsync(v => v.Id == versionId, cancellationToken)
            ?? throw new NotFoundException("ReconstructionVersion", versionId);

        var frag = await dbContext.Fragments
            .SingleOrDefaultAsync(f => f.Id == fragmentId && f.PageId == version.Job.PageId && !f.IsDeleted, cancellationToken)
            ?? throw new NotFoundException("Fragment", fragmentId);

        var placement = version.Placements.SingleOrDefault(p => p.FragmentId == fragmentId)
            ?? throw new DomainValidationException($"Fragment '{fragmentId}' is not placed in version '{versionId}'.");

        frag.DetectionStatus = request.IsVerified ? FragmentDetectionStatus.Reviewed : FragmentDetectionStatus.Detected;
        frag.UpdatedAt = timeProvider.GetUtcNow();

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = version.Job.Page.ProjectId,
            Action = "reconstruction.fragment_reviewed",
            EntityType = "Fragment",
            EntityId = fragmentId,
            MetadataJson = JsonSerializer.Serialize(new
            {
                versionId,
                version.VersionNumber,
                reviewerUserId = userId,
                request.IsVerified,
                request.IsLocked,
                request.ReviewNotes
            }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = frag.UpdatedAt
        });
        await dbContext.SaveChangesAsync(cancellationToken);

        var updatedPlacements = version.Placements.Select(p => new EditablePlacementInput(
            p.FragmentId,
            p.X,
            p.Y,
            p.Rotation,
            p.Scale,
            p.FragmentId == fragmentId && request.IsLocked.HasValue ? request.IsLocked.Value : p.IsLocked,
            p.FragmentId == fragmentId ? request.IsVerified : p.IsVerified,
            p.PlacementSource == PlacementSource.Manual ? "manual" : "automatic")).ToList();

        return await SaveManualVersionAsync(
            userId,
            versionId,
            new SaveManualReconstructionRequest(
                updatedPlacements,
                request.ExpectedLatestVersionNumber,
                string.IsNullOrWhiteSpace(request.ReviewNotes)
                    ? $"Reviewed fragment {frag.FragmentCode}"
                    : $"Reviewed {frag.FragmentCode}: {request.ReviewNotes.Trim()}"),
            cancellationToken);
    }
}
