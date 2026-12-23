using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Entities;
using PaperRebuild.Domain.Enums;
using PaperRebuild.Domain.Exceptions;
using PaperRebuild.Infrastructure.Options;
using PaperRebuild.Infrastructure.Persistence;

namespace PaperRebuild.Infrastructure.Reconstruction;

public sealed class ReconstructionSolverService(
    PaperRebuildDbContext dbContext,
    IResourceOwnershipService ownershipService,
    IMatchingService matchingService,
    IAiReconstructionClient aiReconstructionClient,
    IOptions<AiServiceOptions> aiOptions,
    ICorrelationIdAccessor correlationIdAccessor,
    TimeProvider timeProvider,
    ILogger<ReconstructionSolverService> logger) : IReconstructionSolverService
{
    private const string CurrentSolverVersion = "1.0.0";
    private static readonly JsonSerializerOptions CamelJson = ReconstructionVersionMapper.CamelJson;

    public async Task<ReconstructionVersionDetailDto> SolvePageAsync(
        Guid userId,
        Guid pageId,
        RunGlobalSolveRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsurePageOwnerAsync(pageId, userId, cancellationToken);

        var page = await dbContext.DocumentPages
            .AsNoTracking()
            .Include(p => p.Project)
            .SingleOrDefaultAsync(p => p.Id == pageId, cancellationToken)
            ?? throw new NotFoundException("DocumentPage", pageId);

        if (!string.IsNullOrWhiteSpace(request.IdempotencyKey))
        {
            var existingJob = await dbContext.ReconstructionJobs
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    j => j.PageId == pageId && j.IdempotencyKey == request.IdempotencyKey.Trim(),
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
                    return await GetVersionDetailAsync(userId, existingVersion.Id, cancellationToken);
                }
            }
        }

        var activeFragments = await dbContext.Fragments
            .AsNoTracking()
            .Include(f => f.Features)
            .Where(f => f.PageId == pageId && !f.IsDeleted)
            .OrderBy(f => f.FragmentCode)
            .ToListAsync(cancellationToken);

        if (activeFragments.Count == 0)
        {
            throw new DomainValidationException(
                "At least 1 segmented fragment is required before running the global reconstruction solver.");
        }

        if (activeFragments.Count > aiOptions.Value.MaxFragmentsPerJob)
        {
            throw new DomainValidationException(
                $"Fragment count {activeFragments.Count} exceeds maximum allowed limit of {aiOptions.Value.MaxFragmentsPerJob}.");
        }

        // Resolve matching job (explicit, latest completed, or auto-run pairwise matching).
        Guid? matchJobId = request.MatchJobId;
        if (matchJobId.HasValue)
        {
            var matchJobExists = await dbContext.ReconstructionJobs
                .AsNoTracking()
                .AnyAsync(
                    j => j.Id == matchJobId.Value && j.PageId == pageId && j.JobType == "matching",
                    cancellationToken);
            if (!matchJobExists)
            {
                throw new NotFoundException("MatchingJob", matchJobId.Value);
            }
        }
        else
        {
            matchJobId = await dbContext.ReconstructionJobs
                .AsNoTracking()
                .Where(j => j.PageId == pageId && j.JobType == "matching" && j.Status == JobStatus.Completed)
                .OrderByDescending(j => j.CreatedAt)
                .Select(j => (Guid?)j.Id)
                .FirstOrDefaultAsync(cancellationToken);

            if (matchJobId is null && activeFragments.Count >= 2)
            {
                var matchResult = await matchingService.RunForPageAsync(
                    userId, pageId, new RunMatchingRequest(), cancellationToken);
                matchJobId = matchResult.Job.Id;
            }
        }

        var candidateMatches = matchJobId.HasValue
            ? await dbContext.CandidateMatches
                .AsNoTracking()
                .Where(m => m.JobId == matchJobId.Value)
                .ToListAsync(cancellationToken)
            : [];

        // Build locked anchors map (explicit request overrides or preserves locked anchors from latest version).
        var validFragmentIds = activeFragments.Select(f => f.Id).ToHashSet();
        var lockedAnchors = new List<AiSolverLockedAnchorPayload>();
        var seenLocked = new HashSet<Guid>();

        if (request.LockedAnchors is { Count: > 0 })
        {
            foreach (var a in request.LockedAnchors)
            {
                if (!validFragmentIds.Contains(a.FragmentId))
                {
                    throw new DomainValidationException(
                        $"Locked anchor fragment {a.FragmentId} does not belong to page {pageId}.");
                }
                if (seenLocked.Add(a.FragmentId))
                {
                    lockedAnchors.Add(new AiSolverLockedAnchorPayload(
                        a.FragmentId.ToString(), a.X, a.Y, a.Rotation, a.Scale, a.IsVerified));
                }
            }
        }
        else if (request.UseLockedAnchorsFromLatestVersion)
        {
            var latestVersionId = await dbContext.ReconstructionVersions
                .AsNoTracking()
                .Where(v => v.Job.PageId == pageId)
                .OrderByDescending(v => v.VersionNumber)
                .ThenByDescending(v => v.CreatedAt)
                .Select(v => (Guid?)v.Id)
                .FirstOrDefaultAsync(cancellationToken);

            if (latestVersionId.HasValue)
            {
                var prevLocked = await dbContext.FragmentPlacements
                    .AsNoTracking()
                    .Where(p => p.VersionId == latestVersionId.Value && p.IsLocked)
                    .ToListAsync(cancellationToken);

                foreach (var p in prevLocked)
                {
                    if (validFragmentIds.Contains(p.FragmentId) && seenLocked.Add(p.FragmentId))
                    {
                        lockedAnchors.Add(new AiSolverLockedAnchorPayload(
                            p.FragmentId.ToString(), p.X, p.Y, p.Rotation, p.Scale, p.IsVerified));
                    }
                }
            }
        }

        var solverNodes = activeFragments.Select(MapFragmentNode).ToList();
        var solverEdges = candidateMatches.Select(MapCandidateEdge).ToList();
        var config = request.Config ?? new SolverConfigDto();
        var pageHint = new AiPageDimensionHintPayload(
            page.PageSize ?? page.Project.DefaultPageSize,
            page.Width ?? page.Project.DefaultPageWidth,
            page.Height ?? page.Project.DefaultPageHeight);

        var now = timeProvider.GetUtcNow();
        var job = new ReconstructionJob
        {
            Id = Guid.NewGuid(),
            PageId = pageId,
            JobType = "reconstruction",
            Status = JobStatus.Processing,
            ProgressPercent = 25,
            CurrentStage = "global_layout_solving",
            ConfigJson = JsonSerializer.Serialize(config, CamelJson),
            AlgorithmVersion = CurrentSolverVersion,
            IdempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey) ? null : request.IdempotencyKey.Trim(),
            CorrelationId = correlationIdAccessor.CorrelationId,
            StartedAt = now,
            CreatedAt = now
        };
        dbContext.ReconstructionJobs.Add(job);
        await dbContext.SaveChangesAsync(cancellationToken);

        AiGlobalSolveResult solveResult;
        try
        {
            solveResult = await aiReconstructionClient.SolveLayoutAsync(
                new AiSolveLayoutCommand(solverNodes, solverEdges, lockedAnchors, pageHint, config),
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

        var placements = solveResult.Placements.Select(MapPlacedPose).ToList();
        var unplaced = solveResult.UnplacedFragments.Select(MapUnplaced).ToList();
        var alternatives = solveResult.Alternatives.Select(a => new AlternativeLayoutSummaryDto(
            a.LayoutIndex,
            a.PlacedCount,
            a.UnplacedCount,
            a.GlobalScore,
            a.ContradictionCount,
            a.Reason,
            a.Placements.Select(MapPlacedPose).ToList(),
            a.UnplacedFragments.Select(MapUnplaced).ToList(),
            a.CanvasBounds,
            a.SemanticCompactnessScore)).ToList();

        var version = await PersistImmutableVersionAsync(
            userId,
            page.ProjectId,
            pageId,
            job,
            solveResult.AlgorithmVersion,
            matchJobId,
            solveResult.CanvasBounds,
            solveResult.Diagnostics,
            placements,
            unplaced,
            solveResult.Components,
            solveResult.Contradictions,
            alternatives,
            solveResult.ProcessingMs,
            "reconstruction.solved",
            cancellationToken);

        logger.LogInformation(
            "Global reconstruction solved page {PageId} version {VersionNumber}: placed={Placed}/{Total}, contradictions={Contradictions}",
            pageId,
            version.VersionNumber,
            version.Diagnostics.PlacedCount,
            version.Diagnostics.NodesTotal,
            version.Diagnostics.CycleContradictions + version.Diagnostics.OverlapConflicts);

        return version;
    }

    public async Task<IReadOnlyList<ReconstructionVersionSummaryDto>> ListPageVersionsAsync(
        Guid userId,
        Guid pageId,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsurePageOwnerAsync(pageId, userId, cancellationToken);

        var versions = await dbContext.ReconstructionVersions
            .AsNoTracking()
            .Include(v => v.Job)
            .Where(v => v.Job.PageId == pageId)
            .OrderByDescending(v => v.VersionNumber)
            .ThenByDescending(v => v.CreatedAt)
            .ToListAsync(cancellationToken);

        return versions.Select(v =>
        {
            var meta = DeserializeMetadata(v.MetadataJson);
            var diag = meta.Diagnostics;
            return new ReconstructionVersionSummaryDto(
                v.Id,
                v.JobId,
                v.Job.PageId,
                v.VersionNumber,
                meta.AlgorithmVersion,
                diag.PlacedCount,
                diag.UnplacedCount,
                diag.ComponentCount,
                diag.CycleContradictions + diag.OverlapConflicts,
                diag.GlobalConsistencyScore,
                diag.RequiresManualReview,
                v.CreatedAt,
                !string.IsNullOrWhiteSpace(v.OriginalOutputStorageKey),
                !string.IsNullOrWhiteSpace(v.EnhancedOutputStorageKey),
                meta.EnhancementReport?.AiFillEnabled == true &&
                    !string.IsNullOrWhiteSpace(meta.EnhancementReport.AiFillOutputStorageKey));
        }).ToList();
    }

    public async Task<ReconstructionVersionDetailDto> GetVersionDetailAsync(
        Guid userId,
        Guid versionId,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureVersionOwnerAsync(versionId, userId, cancellationToken);

        var version = await dbContext.ReconstructionVersions
            .AsNoTracking()
            .Include(v => v.Job)
            .Include(v => v.Placements)
            .ThenInclude(p => p.Fragment)
            .SingleOrDefaultAsync(v => v.Id == versionId, cancellationToken)
            ?? throw new NotFoundException("ReconstructionVersion", versionId);

        var meta = DeserializeMetadata(version.MetadataJson);
        var placements = version.Placements
            .OrderBy(p => p.Fragment.FragmentCode)
            .Select(p =>
            {
                meta.PlacementMeta.TryGetValue(p.FragmentId, out var pm);
                return new PlacedFragmentPoseDto(
                    p.Id,
                    p.FragmentId,
                    p.Fragment.FragmentCode,
                    p.X,
                    p.Y,
                    p.Rotation,
                    p.Scale,
                    p.Confidence ?? 0.5,
                    p.IsLocked,
                    p.IsVerified,
                    p.PlacementSource == PlacementSource.Manual ? "manual" : "automatic",
                    pm?.ComponentId ?? "C01",
                    pm?.NeedsReview ?? false,
                    pm?.ReviewReasons ?? []);
            })
            .ToList();

        return new ReconstructionVersionDetailDto(
            version.Id,
            version.JobId,
            version.Job.PageId,
            version.VersionNumber,
            meta.AlgorithmVersion,
            MapJobToDto(version.Job),
            meta.CanvasBounds,
            meta.Diagnostics,
            placements,
            meta.UnplacedFragments,
            meta.Components,
            meta.Contradictions,
            meta.Alternatives,
            version.CreatedAt,
            meta.RenderReport,
            meta.EnhancementReport,
            meta.RestorationReport);
    }

    public async Task<ReconstructionVersionDetailDto> ApplyAlternativeLayoutAsync(
        Guid userId,
        Guid versionId,
        ApplyAlternativeLayoutRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureVersionOwnerAsync(versionId, userId, cancellationToken);

        var source = await dbContext.ReconstructionVersions
            .AsNoTracking()
            .Include(v => v.Job)
            .ThenInclude(j => j.Page)
            .SingleOrDefaultAsync(v => v.Id == versionId, cancellationToken)
            ?? throw new NotFoundException("ReconstructionVersion", versionId);

        var sourceMeta = DeserializeMetadata(source.MetadataJson);
        var selected = sourceMeta.Alternatives.FirstOrDefault(a => a.LayoutIndex == request.LayoutIndex)
            ?? throw new DomainValidationException(
                $"Alternative layout index {request.LayoutIndex} does not exist on version {versionId}.");

        var now = timeProvider.GetUtcNow();
        var job = new ReconstructionJob
        {
            Id = Guid.NewGuid(),
            PageId = source.Job.PageId,
            JobType = "reconstruction",
            Status = JobStatus.Processing,
            ProgressPercent = 50,
            CurrentStage = "apply_alternative_layout",
            ConfigJson = JsonSerializer.Serialize(new { sourceVersionId = versionId, request.LayoutIndex, request.Notes }, CamelJson),
            AlgorithmVersion = sourceMeta.AlgorithmVersion,
            CorrelationId = correlationIdAccessor.CorrelationId,
            StartedAt = now,
            CreatedAt = now
        };
        dbContext.ReconstructionJobs.Add(job);
        await dbContext.SaveChangesAsync(cancellationToken);

        var nextDiag = sourceMeta.Diagnostics with
        {
            PlacedCount = selected.PlacedCount,
            UnplacedCount = selected.UnplacedCount,
            GlobalConsistencyScore = selected.GlobalScore,
            Notes = [.. sourceMeta.Diagnostics.notesOrEmpty(), $"selected_alternative:{selected.LayoutIndex}"]
        };

        return await PersistImmutableVersionAsync(
            userId,
            source.Job.Page.ProjectId,
            source.Job.PageId,
            job,
            sourceMeta.AlgorithmVersion,
            sourceMeta.SourceMatchJobId,
            selected.CanvasBounds,
            nextDiag,
            selected.Placements,
            selected.UnplacedFragments,
            sourceMeta.Components,
            sourceMeta.Contradictions,
            sourceMeta.Alternatives,
            0.0,
            "reconstruction.alternative_applied",
            cancellationToken);
    }

    private async Task<ReconstructionVersionDetailDto> PersistImmutableVersionAsync(
        Guid userId,
        Guid projectId,
        Guid pageId,
        ReconstructionJob job,
        string algorithmVersion,
        Guid? sourceMatchJobId,
        CanvasBoundsDto canvasBounds,
        SolverDiagnosticsDto diagnostics,
        IReadOnlyList<PlacedFragmentPoseDto> placements,
        IReadOnlyList<UnplacedFragmentDto> unplaced,
        IReadOnlyList<ConnectedComponentDto> components,
        IReadOnlyList<ContradictionDto> contradictions,
        IReadOnlyList<AlternativeLayoutSummaryDto> alternatives,
        double processingMs,
        string auditAction,
        CancellationToken cancellationToken)
    {
        var maxVersion = await dbContext.ReconstructionVersions
            .Where(v => v.Job.PageId == pageId)
            .MaxAsync(v => (int?)v.VersionNumber, cancellationToken) ?? 0;

        var completedAt = timeProvider.GetUtcNow();
        var placementMeta = placements.ToDictionary(
            p => p.FragmentId,
            p => new StoredPlacementMeta(p.ComponentId, p.NeedsReview, p.ReviewReasons));

        var meta = new StoredVersionMetadata(
            algorithmVersion,
            sourceMatchJobId,
            canvasBounds,
            diagnostics,
            placementMeta,
            unplaced,
            components,
            contradictions,
            alternatives,
            processingMs);

        var version = new ReconstructionVersion
        {
            Id = Guid.NewGuid(),
            JobId = job.Id,
            VersionNumber = maxVersion + 1,
            MetadataJson = JsonSerializer.Serialize(meta, CamelJson),
            CreatedAt = completedAt,
            CreatedByUserId = userId
        };
        dbContext.ReconstructionVersions.Add(version);

        foreach (var p in placements)
        {
            dbContext.FragmentPlacements.Add(new FragmentPlacement
            {
                Id = Guid.NewGuid(),
                VersionId = version.Id,
                FragmentId = p.FragmentId,
                X = p.X,
                Y = p.Y,
                Rotation = p.Rotation,
                Scale = p.Scale,
                Confidence = p.Confidence,
                IsLocked = p.IsLocked,
                IsVerified = p.IsVerified,
                PlacementSource = string.Equals(p.PlacementSource, "manual", StringComparison.OrdinalIgnoreCase)
                    ? PlacementSource.Manual
                    : PlacementSource.Automatic,
                CreatedAt = completedAt
            });
        }

        job.Status = diagnostics.RequiresManualReview ? JobStatus.RequiresReview : JobStatus.Completed;
        job.ProgressPercent = 100;
        job.CurrentStage = "completed";
        job.CompletedAt = completedAt;

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = projectId,
            Action = auditAction,
            EntityType = "ReconstructionVersion",
            EntityId = version.Id,
            MetadataJson = JsonSerializer.Serialize(new
            {
                pageId,
                version.VersionNumber,
                diagnostics.PlacedCount,
                diagnostics.UnplacedCount,
                diagnostics.GlobalConsistencyScore
            }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = completedAt
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        return await GetVersionDetailAsync(userId, version.Id, cancellationToken);
    }

    private AiSolverFragmentNodePayload MapFragmentNode(Fragment frag)
    {
        var w = frag.Width ?? frag.SourceWidth;
        var h = frag.Height ?? frag.SourceHeight;
        double area = Math.Max(1.0, w * h);
        IReadOnlyList<IReadOnlyList<double>> polygon = [[0.0, 0.0], [w, 0.0], [w, h], [0.0, h]];

        var feat = frag.Features.OrderByDescending(ff => ff.UpdatedAt).FirstOrDefault();
        if (feat is not null && !string.IsNullOrWhiteSpace(feat.GeometryFeaturesJson))
        {
            try
            {
                var geom = JsonSerializer.Deserialize<GeometryFeaturesDto>(feat.GeometryFeaturesJson, CamelJson);
                if (geom is not null)
                {
                    area = Math.Max(1.0, geom.AreaPx);
                    if (geom.Corners.Count >= 3)
                    {
                        polygon = geom.Corners;
                    }
                }
            }
            catch
            {
                // Fallback safely to fragment bounding rectangle.
            }
        }

        return new AiSolverFragmentNodePayload(
            frag.Id.ToString(),
            frag.FragmentCode,
            Math.Max(1, w),
            Math.Max(1, h),
            area,
            polygon,
            frag.DetectionStatus == FragmentDetectionStatus.Reviewed);
    }

    private AiSolverCandidateEdgePayload MapCandidateEdge(CandidateMatch match)
    {
        var breakdown = JsonSerializer.Deserialize<ScoreBreakdownDto>(match.ScoreBreakdownJson, CamelJson);
        var transform = string.IsNullOrWhiteSpace(match.TransformationJson)
            ? null
            : JsonSerializer.Deserialize<PairwiseTransformDto>(match.TransformationJson, CamelJson);

        var isAmbiguousOuter = breakdown?.EvidenceNotes?.Any(
            note => string.Equals(note, "straight_outer_margin_ambiguous", StringComparison.OrdinalIgnoreCase)) == true;

        return new AiSolverCandidateEdgePayload(
            match.Id.ToString(),
            match.FragmentAId.ToString(),
            match.FragmentBId.ToString(),
            match.Score,
            match.Status.ToString().ToLowerInvariant(),
            breakdown?.ConfidenceTier ?? "medium",
            transform?.RelativeRotationDeg ?? 0.0,
            transform?.TranslationXy ?? [0.0, 0.0],
            transform?.AnchorAXy ?? [0.0, 0.0],
            transform?.AnchorBXy ?? [0.0, 0.0],
            transform?.SeamLengthPx ?? 0.0,
            transform?.OverlapPenaltyRatio ?? 0.0,
            isAmbiguousOuter);
    }

    private static PlacedFragmentPoseDto MapPlacedPose(AiPlacedFragmentPoseResult p) =>
        new(
            null,
            Guid.Parse(p.FragmentId),
            p.FragmentCode,
            p.X,
            p.Y,
            p.Rotation,
            p.Scale,
            p.Confidence,
            p.IsLocked,
            p.IsVerified,
            p.PlacementSource,
            p.ComponentId,
            p.NeedsReview,
            p.ReviewReasons);

    private static UnplacedFragmentDto MapUnplaced(AiUnplacedFragmentResult u) =>
        new(
            Guid.Parse(u.FragmentId),
            u.FragmentCode,
            u.Reason,
            u.BestCandidateScore,
            u.CandidateMatchIds);

    private StoredVersionMetadata DeserializeMetadata(string json) =>
        JsonSerializer.Deserialize<StoredVersionMetadata>(json, CamelJson)
        ?? throw new DomainValidationException("Stored reconstruction version metadata is invalid.");

    private static ReconstructionJobDto MapJobToDto(ReconstructionJob job) =>
        ReconstructionVersionMapper.MapJobToDto(job);
}

internal static class SolverDiagnosticExtensions
{
    public static IReadOnlyList<string> notesOrEmpty(this SolverDiagnosticsDto diag) => diag.Notes ?? [];
}
