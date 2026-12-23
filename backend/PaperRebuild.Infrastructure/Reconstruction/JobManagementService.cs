using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Entities;
using PaperRebuild.Domain.Enums;
using PaperRebuild.Domain.Exceptions;
using PaperRebuild.Infrastructure.Persistence;
using StackExchange.Redis;

namespace PaperRebuild.Infrastructure.Reconstruction;

public sealed class JobManagementService(
    PaperRebuildDbContext dbContext,
    IResourceOwnershipService ownershipService,
    IConnectionMultiplexer redis,
    ICorrelationIdAccessor correlationIdAccessor,
    TimeProvider timeProvider) : IJobManagementService
{
    public async Task<IReadOnlyList<ReconstructionJobDto>> ListPageJobsAsync(
        Guid userId,
        Guid pageId,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsurePageOwnerAsync(pageId, userId, cancellationToken);
        var jobs = await dbContext.ReconstructionJobs
            .AsNoTracking()
            .Where(j => j.PageId == pageId)
            .OrderByDescending(j => j.CreatedAt)
            .Take(100)
            .ToListAsync(cancellationToken);

        return jobs.Select(MapJob).ToList();
    }

    public async Task<ReconstructionJobDto> GetJobAsync(
        Guid userId,
        Guid jobId,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureJobOwnerAsync(jobId, userId, cancellationToken);
        var job = await dbContext.ReconstructionJobs
            .AsNoTracking()
            .SingleAsync(j => j.Id == jobId, cancellationToken);
        return MapJob(job);
    }

    public async Task<ReconstructionJobDto> CancelJobAsync(
        Guid userId,
        Guid jobId,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureJobOwnerAsync(jobId, userId, cancellationToken);
        var job = await dbContext.ReconstructionJobs
            .Include(j => j.Page)
            .SingleAsync(j => j.Id == jobId, cancellationToken);

        if (job.Status == JobStatus.Cancelled)
        {
            return MapJob(job);
        }

        if (job.Status is JobStatus.Completed or JobStatus.Failed)
        {
            throw new ConflictException(
                $"Job '{jobId}' is already in terminal state '{job.Status}' and cannot be cancelled.");
        }

        var now = timeProvider.GetUtcNow();
        job.Status = JobStatus.Cancelled;
        job.CurrentStage = "cancelled";
        job.ErrorCode = "JOB_CANCELLED";
        job.ErrorMessage = "Job cancelled by user request.";
        job.CompletedAt = now;

        // Publish non-blocking cancellation marker to Redis so workers skip any queued envelope for this job
        if (redis.IsConnected)
        {
            try
            {
                await redis.GetDatabase().StringSetAsync(
                    $"paperrebuild:job:cancelled:{jobId}",
                    "1",
                    TimeSpan.FromHours(1));
            }
            catch
            {
                // Cancellation DB state remains authoritative even if Redis is briefly disconnected.
            }
        }

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = job.Page.ProjectId,
            Action = "job.cancelled",
            EntityType = "ReconstructionJob",
            EntityId = job.Id,
            CorrelationId = correlationIdAccessor.CorrelationId,
            MetadataJson = JsonSerializer.Serialize(new { jobId = job.Id, job.JobType }),
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        return MapJob(job);
    }

    public async Task<ReconstructionJobDto> RetryJobAsync(
        Guid userId,
        Guid jobId,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureJobOwnerAsync(jobId, userId, cancellationToken);
        var job = await dbContext.ReconstructionJobs
            .Include(j => j.Page)
            .SingleAsync(j => j.Id == jobId, cancellationToken);

        if (job.Status is not (JobStatus.Cancelled or JobStatus.Failed))
        {
            throw new ConflictException(
                $"Only Cancelled or Failed jobs can be retried (current status: '{job.Status}').");
        }

        var now = timeProvider.GetUtcNow();
        job.Status = JobStatus.Queued;
        job.ProgressPercent = 0;
        job.CurrentStage = "requeued";
        job.RetryCount += 1;
        job.ErrorCode = null;
        job.ErrorMessage = null;
        job.CompletedAt = null;
        job.StartedAt = null;

        if (redis.IsConnected)
        {
            try
            {
                await redis.GetDatabase().KeyDeleteAsync($"paperrebuild:job:cancelled:{jobId}");
            }
            catch
            {
                // Non-fatal
            }
        }

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = job.Page.ProjectId,
            Action = "job.retried",
            EntityType = "ReconstructionJob",
            EntityId = job.Id,
            CorrelationId = correlationIdAccessor.CorrelationId,
            MetadataJson = JsonSerializer.Serialize(new { jobId = job.Id, job.RetryCount }),
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        return MapJob(job);
    }

    private static ReconstructionJobDto MapJob(ReconstructionJob job) =>
        new(
            job.Id,
            job.PageId,
            job.JobType,
            job.Status,
            job.ProgressPercent,
            job.CurrentStage,
            job.AlgorithmVersion,
            job.RetryCount,
            job.ErrorCode,
            job.ErrorMessage,
            job.StartedAt,
            job.CompletedAt,
            job.CreatedAt);
}
