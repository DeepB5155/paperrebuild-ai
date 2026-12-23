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

public sealed class ScaleOperationsService(
    PaperRebuildDbContext dbContext,
    IResourceOwnershipService ownershipService,
    IFeatureExtractionService featureService,
    IReconstructionSolverService solverService,
    IAiScaleClient aiScaleClient,
    IOptions<AiServiceOptions> aiOptions,
    ICorrelationIdAccessor correlationIdAccessor,
    TimeProvider timeProvider,
    ILogger<ScaleOperationsService> logger) : IScaleOperationsService
{
    private const string CurrentLargeScaleVersion = "1.0.0";
    private static readonly JsonSerializerOptions CamelJson = ReconstructionVersionMapper.CamelJson;

    public async Task<LargeScalePageSolveResponse> ReconstructLargeScaleAsync(
        Guid userId,
        Guid projectId,
        Guid pageId,
        ReconstructLargeScaleRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureProjectOwnerAsync(projectId, userId, cancellationToken);
        await ownershipService.EnsurePageOwnerAsync(pageId, userId, cancellationToken);

        var page = await dbContext.DocumentPages
            .AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == pageId && p.ProjectId == projectId, cancellationToken)
            ?? throw new NotFoundException("DocumentPage", pageId);

        var activeFragments = await dbContext.Fragments
            .Include(f => f.Features)
            .Where(f => f.PageId == pageId && !f.IsDeleted)
            .OrderBy(f => f.FragmentCode)
            .ToListAsync(cancellationToken);

        if (activeFragments.Count < 2)
        {
            throw new DomainValidationException(
                "At least 2 active fragments are required for large-scale matching & reconstruction.");
        }

        if (activeFragments.Count > aiOptions.Value.MaxFragmentsPerJob)
        {
            throw new DomainValidationException(
                $"Fragment count {activeFragments.Count} exceeds configured limit of {aiOptions.Value.MaxFragmentsPerJob}.");
        }

        var matchInputs = new List<AiMatchingFragmentInput>(activeFragments.Count);
        var solverNodes = new List<AiSolverFragmentNodePayload>(activeFragments.Count);

        foreach (var frag in activeFragments)
        {
            var feat = frag.Features.OrderByDescending(ff => ff.UpdatedAt).FirstOrDefault();
            FragmentFeatureDetailDto detail = feat is null
                ? await featureService.ExtractForFragmentAsync(userId, frag.Id, new ExtractFeaturesRequest(), cancellationToken)
                : await featureService.GetFragmentFeaturesAsync(userId, frag.Id, feat.FeatureVersion, cancellationToken);

            matchInputs.Add(new AiMatchingFragmentInput(
                frag.Id.ToString(),
                frag.FragmentCode,
                frag.EdgeType.ToString().ToLowerInvariant(),
                detail.Geometry.Corners,
                detail.Geometry,
                detail.Edges,
                detail.Visual,
                detail.Ocr));

            solverNodes.Add(new AiSolverFragmentNodePayload(
                frag.Id.ToString(),
                frag.FragmentCode,
                Math.Max(1, frag.Width ?? frag.SourceWidth),
                Math.Max(1, frag.Height ?? frag.SourceHeight),
                Math.Max(1.0, detail.Geometry.AreaPx),
                detail.Geometry.Corners,
                frag.DetectionStatus == FragmentDetectionStatus.Reviewed));
        }

        AiScaleIncrementalDeltaPayload? delta = null;
        if (request.EnableIncrementalReuse && request.BaseVersionId.HasValue)
        {
            var baseDetail = await solverService.GetVersionDetailAsync(userId, request.BaseVersionId.Value, cancellationToken);
            if (baseDetail.PageId != pageId)
            {
                throw new DomainValidationException("BaseVersionId does not belong to the target page.");
            }
            var priorPoses = baseDetail.Placements.Select(p => new AiPlacedFragmentPoseResult(
                p.FragmentId.ToString(),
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
                p.ReviewReasons)).ToList();

            var changedIds = request.ChangedFragmentIds?.Select(id => id.ToString()).ToList() ?? [];
            delta = new AiScaleIncrementalDeltaPayload(priorPoses, changedIds);
        }

        var startedAt = timeProvider.GetUtcNow();
        var job = new ReconstructionJob
        {
            Id = Guid.NewGuid(),
            PageId = pageId,
            JobType = "large_scale_reconstruction",
            Status = JobStatus.Processing,
            ProgressPercent = 25,
            CurrentStage = "coarse_to_fine_matching_and_hierarchical_solve",
            ConfigJson = JsonSerializer.Serialize(request, CamelJson),
            AlgorithmVersion = CurrentLargeScaleVersion,
            CorrelationId = correlationIdAccessor.CorrelationId,
            StartedAt = startedAt,
            CreatedAt = startedAt
        };
        dbContext.ReconstructionJobs.Add(job);
        await dbContext.SaveChangesAsync(cancellationToken);

        AiScaleSolveResult aiRes;
        try
        {
            aiRes = await aiScaleClient.MatchAndSolveAsync(
                new AiScaleSolveCommand(
                    matchInputs,
                    solverNodes,
                    [],
                    [],
                    page.Width.HasValue && page.Height.HasValue
                        ? new AiPageDimensionHintPayload(page.PageSize, page.Width, page.Height)
                        : null,
                    new
                    {
                        topKPerFragment = Math.Clamp(request.TopKPerFragment, 1, 50),
                        maxCandidatesTotal = Math.Clamp(request.MaxCandidatesTotal, 10, 25000),
                        minScoreThreshold = Math.Clamp(request.MinScoreThreshold, 0.0, 1.0),
                        allowRotation = request.AllowRotation,
                        enableCoarsePrefilter = request.EnableCoarsePrefilter,
                    },
                    new
                    {
                        generateAlternatives = activeFragments.Count <= 80,
                        refineIterations = activeFragments.Count <= 250 ? 4 : 2,
                    },
                    new
                    {
                        clusterMaxSize = Math.Clamp(request.ClusterMaxSize, 4, 250),
                        enableHierarchicalStaging = request.EnableHierarchical,
                        enableIncrementalReuse = request.EnableIncrementalReuse,
                    },
                    delta),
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

        var solve = aiRes.SolveResult;
        var nextVersionNumber = (await dbContext.ReconstructionVersions
            .Where(v => v.Job.PageId == pageId)
            .MaxAsync(v => (int?)v.VersionNumber, cancellationToken) ?? 0) + 1;

        var placementMeta = solve.Placements.ToDictionary(
            p => Guid.Parse(p.FragmentId),
            p => new StoredPlacementMeta(p.ComponentId, p.NeedsReview, p.ReviewReasons));

        var meta = new StoredVersionMetadata(
            aiRes.AlgorithmVersion,
            null,
            solve.CanvasBounds,
            solve.Diagnostics,
            placementMeta,
            solve.UnplacedFragments.Select(u => new UnplacedFragmentDto(
                Guid.Parse(u.FragmentId), u.FragmentCode, u.Reason, u.BestCandidateScore, u.CandidateMatchIds)).ToList(),
            solve.Components,
            solve.Contradictions,
            [],
            aiRes.HierarchicalReport.SolveMs);

        var completedAt = timeProvider.GetUtcNow();
        var version = new ReconstructionVersion
        {
            Id = Guid.NewGuid(),
            JobId = job.Id,
            VersionNumber = nextVersionNumber,
            MetadataJson = JsonSerializer.Serialize(meta, CamelJson),
            CreatedAt = completedAt,
            CreatedByUserId = userId
        };
        dbContext.ReconstructionVersions.Add(version);

        foreach (var p in solve.Placements)
        {
            dbContext.FragmentPlacements.Add(new FragmentPlacement
            {
                Id = Guid.NewGuid(),
                VersionId = version.Id,
                FragmentId = Guid.Parse(p.FragmentId),
                X = p.X,
                Y = p.Y,
                Rotation = p.Rotation,
                Scale = p.Scale,
                Confidence = p.Confidence,
                IsLocked = p.IsLocked,
                IsVerified = p.IsVerified,
                PlacementSource = PlacementSource.Automatic,
                CreatedAt = completedAt
            });
        }

        job.Status = solve.Diagnostics.RequiresManualReview ? JobStatus.RequiresReview : JobStatus.Completed;
        job.ProgressPercent = 100;
        job.CurrentStage = "completed";
        job.CompletedAt = completedAt;

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = projectId,
            Action = "reconstruction.large_scale_solved",
            EntityType = "ReconstructionVersion",
            EntityId = version.Id,
            MetadataJson = JsonSerializer.Serialize(new
            {
                aiRes.FragmentCount,
                aiRes.PairsConsidered,
                aiRes.PairsFilteredOut,
                aiRes.HierarchicalReport.HierarchicalStagingUsed,
                aiRes.HierarchicalReport.ReusedFragmentCount,
                aiRes.PeakMemoryMb
            }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = completedAt
        });

        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Large-scale solve Version {VersionNumber} ({VersionId}): fragments={Count}, filtered={Filtered}, placed={Placed}, reused={Reused}",
            version.VersionNumber,
            version.Id,
            aiRes.FragmentCount,
            aiRes.PairsFilteredOut,
            solve.Placements.Count,
            aiRes.HierarchicalReport.ReusedFragmentCount);

        var detailDto = await solverService.GetVersionDetailAsync(userId, version.Id, cancellationToken);
        return new LargeScalePageSolveResponse(
            aiRes.AlgorithmVersion,
            aiRes.FragmentCount,
            aiRes.PairsConsidered,
            aiRes.PairsFilteredOut,
            aiRes.CandidatesRetained,
            aiRes.MatchingMs,
            aiRes.PeakMemoryMb,
            aiRes.HierarchicalReport,
            detailDto);
    }

    public Task<Phase18StressReportDto> GetStressBenchmarkReportAsync(
        string scalesCsv,
        CancellationToken cancellationToken) =>
        aiScaleClient.GetStressReportAsync(scalesCsv, cancellationToken);
}
