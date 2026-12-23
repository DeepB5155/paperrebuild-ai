using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Entities;
using PaperRebuild.Domain.Enums;
using PaperRebuild.Domain.Exceptions;
using PaperRebuild.Infrastructure.Persistence;
using PaperRebuild.Infrastructure.Reconstruction;

namespace PaperRebuild.Infrastructure.Commercial;

public sealed class AdminGovernanceService(
    PaperRebuildDbContext dbContext,
    IBillingService billingService,
    ICorrelationIdAccessor correlationIdAccessor,
    TimeProvider timeProvider) : IAdminGovernanceService
{
    private static readonly JsonSerializerOptions CamelJson = ReconstructionVersionMapper.CamelJson;

    public async Task<AdminOverviewDto> GetOverviewAsync(Guid adminUserId, CancellationToken cancellationToken)
    {
        await EnsureAdminAsync(adminUserId, cancellationToken);

        var totalUsers = await dbContext.Users.CountAsync(cancellationToken);
        var activeUsers = await dbContext.Users.CountAsync(u => u.IsActive, cancellationToken);
        var suspendedUsers = totalUsers - activeUsers;
        var flaggedUsers = await dbContext.Users.CountAsync(u => u.IsAbuseFlagged, cancellationToken);
        var totalProjects = await dbContext.Projects.CountAsync(cancellationToken);
        var totalJobs = await dbContext.ReconstructionJobs.CountAsync(cancellationToken);
        var failedJobs = await dbContext.ReconstructionJobs.CountAsync(j => j.Status == JobStatus.Failed, cancellationToken);

        var uploadStorage = await dbContext.Uploads.Select(u => (long?)u.FileSize).SumAsync(cancellationToken) ?? 0L;
        var exportStorage = await dbContext.ExportedFiles.Select(e => (long?)e.FileSizeBytes).SumAsync(cancellationToken) ?? 0L;

        var activePaidSubs = await dbContext.UserSubscriptions
            .Where(s => s.Status == "active" && s.MonthlyPriceCents > 0)
            .ToListAsync(cancellationToken);
        var openAbuse = await dbContext.AbuseReports.CountAsync(a => a.Status == "Open" || a.Status == "UnderReview", cancellationToken);

        return new AdminOverviewDto(
            totalUsers,
            activeUsers,
            suspendedUsers,
            flaggedUsers,
            totalProjects,
            totalJobs,
            failedJobs,
            uploadStorage + exportStorage,
            activePaidSubs.Count,
            activePaidSubs.Sum(s => (long)s.MonthlyPriceCents),
            openAbuse,
            timeProvider.GetUtcNow());
    }

    public async Task<IReadOnlyList<AdminUserSummaryDto>> ListUsersAsync(Guid adminUserId, CancellationToken cancellationToken)
    {
        await EnsureAdminAsync(adminUserId, cancellationToken);

        var users = await dbContext.Users
            .AsNoTracking()
            .OrderByDescending(u => u.CreatedAt)
            .Take(200)
            .ToListAsync(cancellationToken);

        var subs = await dbContext.UserSubscriptions.AsNoTracking()
            .ToDictionaryAsync(s => s.UserId, s => s.PlanCode, cancellationToken);

        var projCounts = await dbContext.Projects.AsNoTracking()
            .GroupBy(p => p.UserId)
            .Select(g => new { UserId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.UserId, x => x.Count, cancellationToken);

        var uploadSums = await dbContext.Uploads.AsNoTracking()
            .GroupBy(u => u.Project.UserId)
            .Select(g => new { UserId = g.Key, Bytes = g.Sum(x => x.FileSize) })
            .ToDictionaryAsync(x => x.UserId, x => x.Bytes, cancellationToken);

        return users.Select(u => new AdminUserSummaryDto(
            u.Id,
            u.Email,
            u.DisplayName,
            u.PlatformRole,
            u.IsActive,
            u.IsAbuseFlagged,
            u.AbuseNotes,
            subs.GetValueOrDefault(u.Id, "free"),
            projCounts.GetValueOrDefault(u.Id, 0),
            uploadSums.GetValueOrDefault(u.Id, 0L),
            u.CreatedAt)).ToList();
    }

    public async Task<AdminUserSummaryDto> UpdateUserStatusAsync(
        Guid adminUserId,
        Guid targetUserId,
        AdminUpdateUserRequest request,
        CancellationToken cancellationToken)
    {
        await EnsureAdminAsync(adminUserId, cancellationToken);

        if (adminUserId == targetUserId && request.IsActive == false)
        {
            throw new DomainValidationException("Administrators cannot suspend their own account.");
        }

        var target = await dbContext.Users.SingleOrDefaultAsync(u => u.Id == targetUserId, cancellationToken)
            ?? throw new NotFoundException("User", targetUserId);

        if (request.IsActive.HasValue)
        {
            target.IsActive = request.IsActive.Value;
        }
        if (!string.IsNullOrWhiteSpace(request.PlatformRole))
        {
            var r = request.PlatformRole.Trim();
            if (r is not ("User" or "Admin"))
            {
                throw new DomainValidationException("PlatformRole must be 'User' or 'Admin'.");
            }
            target.PlatformRole = r;
        }
        if (request.IsAbuseFlagged.HasValue)
        {
            target.IsAbuseFlagged = request.IsAbuseFlagged.Value;
        }
        if (request.AbuseNotes is not null)
        {
            target.AbuseNotes = string.IsNullOrWhiteSpace(request.AbuseNotes) ? null : request.AbuseNotes.Trim();
        }

        var now = timeProvider.GetUtcNow();
        target.UpdatedAt = now;

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = adminUserId,
            Action = "admin.user_updated",
            EntityType = "user",
            EntityId = targetUserId,
            MetadataJson = JsonSerializer.Serialize(new
            {
                target.IsActive,
                target.PlatformRole,
                target.IsAbuseFlagged,
                target.AbuseNotes
            }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);

        var subPlan = await dbContext.UserSubscriptions
            .Where(s => s.UserId == targetUserId)
            .Select(s => s.PlanCode)
            .FirstOrDefaultAsync(cancellationToken) ?? "free";
        var projCount = await dbContext.Projects.CountAsync(p => p.UserId == targetUserId, cancellationToken);
        var uploadBytes = await dbContext.Uploads
            .Where(u => u.Project.UserId == targetUserId)
            .Select(u => (long?)u.FileSize)
            .SumAsync(cancellationToken) ?? 0L;

        return new AdminUserSummaryDto(
            target.Id, target.Email, target.DisplayName, target.PlatformRole,
            target.IsActive, target.IsAbuseFlagged, target.AbuseNotes, subPlan,
            projCount, uploadBytes, target.CreatedAt);
    }

    public async Task<IReadOnlyList<AdminProjectSummaryDto>> ListProjectsAsync(Guid adminUserId, CancellationToken cancellationToken)
    {
        await EnsureAdminAsync(adminUserId, cancellationToken);

        return await dbContext.Projects
            .AsNoTracking()
            .OrderByDescending(p => p.UpdatedAt)
            .Take(200)
            .Select(p => new AdminProjectSummaryDto(
                p.Id,
                p.Name,
                p.UserId,
                p.User.Email,
                p.Status.ToString(),
                p.Pages.Count,
                p.Uploads.Sum(u => u.FileSize),
                p.UpdatedAt))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<AdminJobSummaryDto>> ListJobsAsync(Guid adminUserId, CancellationToken cancellationToken)
    {
        await EnsureAdminAsync(adminUserId, cancellationToken);

        return await dbContext.ReconstructionJobs
            .AsNoTracking()
            .OrderByDescending(j => j.CreatedAt)
            .Take(200)
            .Select(j => new AdminJobSummaryDto(
                j.Id,
                j.PageId,
                j.Page.ProjectId,
                j.JobType,
                j.Status.ToString(),
                j.ProgressPercent,
                j.ErrorMessage,
                j.CreatedAt,
                j.CompletedAt))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<AbuseReportDto>> ListAbuseReportsAsync(Guid adminUserId, CancellationToken cancellationToken)
    {
        await EnsureAdminAsync(adminUserId, cancellationToken);

        var items = await dbContext.AbuseReports
            .AsNoTracking()
            .OrderByDescending(a => a.CreatedAt)
            .Take(200)
            .ToListAsync(cancellationToken);

        return items.Select(MapAbuseDto).ToList();
    }

    public async Task<AbuseReportDto> CreateAbuseReportAsync(
        Guid reporterUserId,
        CreateAbuseReportRequest request,
        CancellationToken cancellationToken)
    {
        var desc = (request.Description ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(desc))
        {
            throw new DomainValidationException("Abuse report description is required.");
        }

        var now = timeProvider.GetUtcNow();
        var report = new AbuseReport
        {
            Id = Guid.NewGuid(),
            ReporterUserId = reporterUserId,
            TargetUserId = request.TargetUserId,
            TargetProjectId = request.TargetProjectId,
            Category = string.IsNullOrWhiteSpace(request.Category) ? "other" : request.Category.Trim().ToLowerInvariant(),
            Description = desc,
            Status = "Open",
            CreatedAt = now,
            UpdatedAt = now
        };
        dbContext.AbuseReports.Add(report);

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = reporterUserId,
            ProjectId = request.TargetProjectId,
            Action = "abuse.report_submitted",
            EntityType = "abuse_report",
            EntityId = report.Id,
            MetadataJson = JsonSerializer.Serialize(new { report.Category, report.TargetUserId }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        return MapAbuseDto(report);
    }

    public async Task<AbuseReportDto> ResolveAbuseReportAsync(
        Guid adminUserId,
        Guid reportId,
        ResolveAbuseReportRequest request,
        CancellationToken cancellationToken)
    {
        await EnsureAdminAsync(adminUserId, cancellationToken);

        if (request.Status is not ("UnderReview" or "Resolved" or "Dismissed"))
        {
            throw new DomainValidationException("Status must be 'UnderReview', 'Resolved', or 'Dismissed'.");
        }

        var report = await dbContext.AbuseReports.SingleOrDefaultAsync(r => r.Id == reportId, cancellationToken)
            ?? throw new NotFoundException("AbuseReport", reportId);

        var now = timeProvider.GetUtcNow();
        report.Status = request.Status;
        report.ResolutionAction = (request.ResolutionAction ?? string.Empty).Trim();
        report.ReviewedByAdminUserId = adminUserId;
        report.ReviewedAt = now;
        report.UpdatedAt = now;

        if (request.SuspendTargetUser && report.TargetUserId.HasValue && report.TargetUserId.Value != adminUserId)
        {
            var targetUser = await dbContext.Users.SingleOrDefaultAsync(u => u.Id == report.TargetUserId.Value, cancellationToken);
            if (targetUser is not null)
            {
                targetUser.IsActive = false;
                targetUser.IsAbuseFlagged = true;
                targetUser.AbuseNotes = $"Suspended via abuse report {report.Id}: {report.ResolutionAction}";
                targetUser.UpdatedAt = now;
            }
        }

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = adminUserId,
            Action = "admin.abuse_report_resolved",
            EntityType = "abuse_report",
            EntityId = report.Id,
            MetadataJson = JsonSerializer.Serialize(new
            {
                report.Status,
                report.ResolutionAction,
                request.SuspendTargetUser
            }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        return MapAbuseDto(report);
    }

    public async Task<IReadOnlyList<AuditLogEntryDto>> ListAuditLogsAsync(
        Guid requesterUserId,
        bool adminScope,
        int limit,
        CancellationToken cancellationToken)
    {
        if (adminScope)
        {
            await EnsureAdminAsync(requesterUserId, cancellationToken);
        }

        var q = dbContext.AuditEvents.AsNoTracking();
        if (!adminScope)
        {
            q = q.Where(a => a.UserId == requesterUserId);
        }

        var capped = Math.Clamp(limit, 1, 250);
        return await q
            .OrderByDescending(a => a.CreatedAt)
            .Take(capped)
            .Select(a => new AuditLogEntryDto(
                a.Id,
                a.UserId,
                a.ProjectId,
                a.Action,
                a.EntityType,
                a.EntityId,
                a.MetadataJson,
                a.CorrelationId,
                a.CreatedAt))
            .ToListAsync(cancellationToken);
    }

    public async Task<UsageAnalyticsReportDto> GetUsageAnalyticsAsync(Guid userId, CancellationToken cancellationToken)
    {
        var dashboard = await billingService.GetBillingDashboardAsync(userId, cancellationToken);
        var now = timeProvider.GetUtcNow();
        var periodStart = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);

        var grouped = await dbContext.UsageMeterEvents
            .AsNoTracking()
            .Where(e => e.UserId == userId && e.RecordedAt >= periodStart)
            .GroupBy(e => e.MetricType)
            .Select(g => new UsageAnalyticsPointDto(
                g.Key,
                g.Sum(x => x.Quantity),
                g.Count()))
            .OrderBy(p => p.MetricType)
            .ToListAsync(cancellationToken);

        return new UsageAnalyticsReportDto(periodStart, periodStart.AddMonths(1), dashboard.Usage, grouped);
    }

    private async Task EnsureAdminAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await dbContext.Users
            .AsNoTracking()
            .SingleOrDefaultAsync(u => u.Id == userId, cancellationToken);

        if (user is null || !user.IsActive || !string.Equals(user.PlatformRole, "Admin", StringComparison.Ordinal))
        {
            throw new ForbiddenException("Administrator privileges are required for this operation.");
        }
    }

    private static AbuseReportDto MapAbuseDto(AbuseReport a) => new(
        a.Id,
        a.ReporterUserId,
        a.TargetUserId,
        a.TargetProjectId,
        a.Category,
        a.Description,
        a.Status,
        a.ResolutionAction,
        a.ReviewedByAdminUserId,
        a.ReviewedAt,
        a.CreatedAt);
}
