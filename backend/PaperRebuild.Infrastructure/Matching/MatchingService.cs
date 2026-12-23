using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.Common;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Entities;
using PaperRebuild.Domain.Enums;
using PaperRebuild.Domain.Exceptions;
using PaperRebuild.Infrastructure.Options;
using PaperRebuild.Infrastructure.Persistence;

namespace PaperRebuild.Infrastructure.Matching;

public sealed class MatchingService(
    PaperRebuildDbContext dbContext,
    IResourceOwnershipService ownershipService,
    IFeatureExtractionService featureService,
    IAiMatchingClient aiMatchingClient,
    IOptions<AiServiceOptions> aiOptions,
    ICorrelationIdAccessor correlationIdAccessor,
    TimeProvider timeProvider,
    ILogger<MatchingService> logger) : IMatchingService
{
    private const string CurrentMatchingVersion = "1.0.0";

    private static readonly JsonSerializerOptions CamelJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private sealed record StoredMatchRunMetadata(int PairsConsidered, int PairsFilteredOut);

    public async Task<RunMatchingResponse> RunForPageAsync(
        Guid userId,
        Guid pageId,
        RunMatchingRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsurePageOwnerAsync(pageId, userId, cancellationToken);

        var page = await dbContext.DocumentPages
            .AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == pageId, cancellationToken)
            ?? throw new NotFoundException("DocumentPage", pageId);

        if (!string.IsNullOrWhiteSpace(request.IdempotencyKey))
        {
            var existingJob = await dbContext.ReconstructionJobs
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    j => j.PageId == pageId && j.IdempotencyKey == request.IdempotencyKey.Trim(),
                    cancellationToken);

            if (existingJob is not null && existingJob.Status == JobStatus.Completed)
            {
                var existingMatches = await dbContext.CandidateMatches
                    .AsNoTracking()
                    .Include(m => m.FragmentA)
                    .Include(m => m.FragmentB)
                    .Where(m => m.JobId == existingJob.Id)
                    .OrderByDescending(m => m.Score)
                    .ToListAsync(cancellationToken);

                return new RunMatchingResponse(
                    MapJobToDto(existingJob),
                    existingMatches.Count,
                    0,
                    existingMatches.Select(MapMatchToDto).ToList());
            }
        }

        var activeFragments = await dbContext.Fragments
            .Include(f => f.Features)
            .Where(f => f.PageId == pageId && !f.IsDeleted)
            .OrderBy(f => f.FragmentCode)
            .ToListAsync(cancellationToken);

        if (activeFragments.Count < 2)
        {
            throw new DomainValidationException(
                "At least 2 segmented fragments are required on the page to run pairwise matching.");
        }

        if (activeFragments.Count > aiOptions.Value.MaxFragmentsPerJob)
        {
            throw new DomainValidationException(
                $"Fragment count {activeFragments.Count} exceeds maximum allowed limit of {aiOptions.Value.MaxFragmentsPerJob}.");
        }

        // Automatically populate Phase 8 features for any fragment not yet extracted.
        var matchingInputs = new List<AiMatchingFragmentInput>(activeFragments.Count);
        foreach (var frag in activeFragments)
        {
            var feat = frag.Features.OrderByDescending(ff => ff.UpdatedAt).FirstOrDefault();
            FragmentFeatureDetailDto detail = feat is null
                ? await featureService.ExtractForFragmentAsync(userId, frag.Id, new ExtractFeaturesRequest(), cancellationToken)
                : await featureService.GetFragmentFeaturesAsync(userId, frag.Id, feat.FeatureVersion, cancellationToken);

            if (detail.Visual.RgbHistogram24 is null ||
                detail.Visual.GradientOrientationHist8 is null ||
                detail.Visual.TextureHistogram8 is null)
            {
                detail = await featureService.ExtractForFragmentAsync(
                    userId,
                    frag.Id,
                    new ExtractFeaturesRequest(Force: true),
                    cancellationToken);
            }

            matchingInputs.Add(new AiMatchingFragmentInput(
                frag.Id.ToString(),
                frag.FragmentCode,
                frag.EdgeType.ToString().ToLowerInvariant(),
                detail.Geometry.Corners,
                detail.Geometry,
                detail.Edges,
                detail.Visual,
                detail.Ocr));
        }

        var now = timeProvider.GetUtcNow();
        var weights = request.Weights ?? new MatchingWeightsDto();
        var configPayload = new AiMatchingConfigPayload(
            Math.Clamp(request.TopKPerFragment, 1, 50),
            Math.Clamp(request.MaxCandidatesTotal, 10, 5000),
            Math.Clamp(request.MinEdgeLengthRatio, 0.1, 1.0),
            Math.Clamp(request.MinScoreThreshold, 0.0, 1.0),
            request.AllowRotation,
            weights);

        var job = new ReconstructionJob
        {
            Id = Guid.NewGuid(),
            PageId = pageId,
            JobType = "matching",
            Status = JobStatus.Processing,
            ProgressPercent = 20,
            CurrentStage = "pairwise_matching",
            ConfigJson = JsonSerializer.Serialize(configPayload, CamelJson),
            AlgorithmVersion = CurrentMatchingVersion,
            IdempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey) ? null : request.IdempotencyKey.Trim(),
            CorrelationId = correlationIdAccessor.CorrelationId,
            StartedAt = now,
            CreatedAt = now
        };
        dbContext.ReconstructionJobs.Add(job);
        await dbContext.SaveChangesAsync(cancellationToken);

        AiRunMatchingResult aiResult;
        try
        {
            aiResult = await aiMatchingClient.RunMatchingAsync(
                new AiRunMatchingCommand(matchingInputs, configPayload),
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

        var fragLookup = activeFragments.ToDictionary(f => f.Id);
        var completedAt = timeProvider.GetUtcNow();
        var entities = new List<CandidateMatch>(aiResult.Candidates.Count);

        foreach (var cand in aiResult.Candidates)
        {
            if (!Guid.TryParse(cand.FragmentAId, out var fragAId) ||
                !Guid.TryParse(cand.FragmentBId, out var fragBId) ||
                fragAId == fragBId)
            {
                continue;
            }

            var entity = new CandidateMatch
            {
                Id = Guid.NewGuid(),
                JobId = job.Id,
                FragmentAId = fragAId,
                FragmentBId = fragBId,
                Score = cand.Score,
                RankForA = cand.RankForA,
                EdgeAClass = cand.EdgeAClass,
                EdgeBClass = cand.EdgeBClass,
                ScoreBreakdownJson = JsonSerializer.Serialize(cand.ScoreBreakdown, CamelJson),
                TransformationJson = JsonSerializer.Serialize(cand.Transform, CamelJson),
                Status = CandidateMatchStatus.Proposed,
                CreatedAt = completedAt,
                UpdatedAt = completedAt,
                FragmentA = fragLookup[fragAId],
                FragmentB = fragLookup[fragBId]
            };
            dbContext.CandidateMatches.Add(entity);
            entities.Add(entity);
        }

        job.Status = JobStatus.Completed;
        job.ProgressPercent = 100;
        job.CurrentStage = "completed";
        job.AlgorithmVersion = aiResult.AlgorithmVersion;
        job.CompletedAt = completedAt;

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = page.ProjectId,
            Action = "page.matched",
            EntityType = "reconstruction_job",
            EntityId = job.Id,
            MetadataJson = JsonSerializer.Serialize(new
            {
                PageId = pageId,
                aiResult.FragmentCount,
                aiResult.PairsConsidered,
                CandidatesPersisted = entities.Count
            }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = completedAt
        });

        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Pairwise matching job {JobId} completed for page {PageId}: {Candidates} candidates",
            job.Id, pageId, entities.Count);

        return new RunMatchingResponse(
            MapJobToDto(job),
            aiResult.PairsConsidered,
            aiResult.PairsFilteredOut,
            entities.Select(MapMatchToDto).ToList());
    }

    public async Task<PagedResult<CandidateMatchDto>> ListByJobAsync(
        Guid userId,
        Guid jobId,
        CandidateMatchListQuery query,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureJobOwnerAsync(jobId, userId, cancellationToken);
        return await QueryMatchesAsync(m => m.JobId == jobId, query, cancellationToken);
    }

    public async Task<PagedResult<CandidateMatchDto>> ListLatestByPageAsync(
        Guid userId,
        Guid pageId,
        CandidateMatchListQuery query,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsurePageOwnerAsync(pageId, userId, cancellationToken);

        var latestJobId = await dbContext.ReconstructionJobs
            .AsNoTracking()
            .Where(j => j.PageId == pageId && j.JobType == "matching" && j.Status == JobStatus.Completed)
            .OrderByDescending(j => j.CreatedAt)
            .Select(j => (Guid?)j.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (!latestJobId.HasValue)
        {
            return new PagedResult<CandidateMatchDto>([], query.Page, query.PageSize, 0);
        }

        return await QueryMatchesAsync(m => m.JobId == latestJobId.Value, query, cancellationToken);
    }

    public async Task<CandidateMatchDto> UpdateStatusAsync(
        Guid userId,
        Guid matchId,
        UpdateCandidateMatchStatusRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureMatchOwnerAsync(matchId, userId, cancellationToken);

        var match = await dbContext.CandidateMatches
            .Include(m => m.FragmentA)
            .Include(m => m.FragmentB)
            .Include(m => m.Job)
            .ThenInclude(j => j.Page)
            .SingleOrDefaultAsync(m => m.Id == matchId, cancellationToken)
            ?? throw new NotFoundException("CandidateMatch", matchId);

        var now = timeProvider.GetUtcNow();
        match.Status = request.Status;
        match.UpdatedAt = now;

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = match.Job.Page.ProjectId,
            Action = "match.reviewed",
            EntityType = "candidate_match",
            EntityId = match.Id,
            MetadataJson = JsonSerializer.Serialize(new
            {
                match.FragmentA.FragmentCode,
                TargetCode = match.FragmentB.FragmentCode,
                Status = match.Status.ToString()
            }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        return MapMatchToDto(match);
    }

    private async Task<PagedResult<CandidateMatchDto>> QueryMatchesAsync(
        System.Linq.Expressions.Expression<Func<CandidateMatch, bool>> filterExpr,
        CandidateMatchListQuery query,
        CancellationToken cancellationToken)
    {
        var baseQuery = dbContext.CandidateMatches
            .AsNoTracking()
            .Include(m => m.FragmentA)
            .Include(m => m.FragmentB)
            .Where(filterExpr);

        if (query.Status.HasValue)
        {
            baseQuery = baseQuery.Where(m => m.Status == query.Status.Value);
        }

        if (query.FragmentId.HasValue)
        {
            var fid = query.FragmentId.Value;
            baseQuery = baseQuery.Where(m => m.FragmentAId == fid || m.FragmentBId == fid);
        }

        if (query.MinScore.HasValue)
        {
            baseQuery = baseQuery.Where(m => m.Score >= query.MinScore.Value);
        }

        baseQuery = baseQuery.OrderByDescending(m => m.Score);

        var paged = await baseQuery.ToPagedResultAsync(new PagedRequest(query.Page, query.PageSize), cancellationToken);
        return new PagedResult<CandidateMatchDto>(
            paged.Items.Select(MapMatchToDto).ToList(),
            paged.Page,
            paged.PageSize,
            paged.TotalCount);
    }

    private static ReconstructionJobDto MapJobToDto(ReconstructionJob j) => new(
        j.Id,
        j.PageId,
        j.JobType,
        j.Status,
        j.ProgressPercent,
        j.CurrentStage,
        j.AlgorithmVersion,
        j.RetryCount,
        j.ErrorCode,
        j.ErrorMessage,
        j.StartedAt,
        j.CompletedAt,
        j.CreatedAt);

    private static CandidateMatchDto MapMatchToDto(CandidateMatch m)
    {
        var breakdown = JsonSerializer.Deserialize<ScoreBreakdownDto>(m.ScoreBreakdownJson, CamelJson)!;
        var transform = JsonSerializer.Deserialize<PairwiseTransformDto>(m.TransformationJson ?? "{}", CamelJson)!;
        return new CandidateMatchDto(
            m.Id,
            m.JobId,
            m.FragmentAId,
            m.FragmentBId,
            m.FragmentA?.FragmentCode ?? string.Empty,
            m.FragmentB?.FragmentCode ?? string.Empty,
            m.RankForA,
            m.EdgeAClass,
            m.EdgeBClass,
            m.Score,
            m.Status,
            breakdown,
            transform,
            m.CreatedAt,
            m.UpdatedAt);
    }
}
