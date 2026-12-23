using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.Common;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Entities;
using PaperRebuild.Domain.Exceptions;
using PaperRebuild.Infrastructure.Persistence;
using PaperRebuild.Infrastructure.Reconstruction;

namespace PaperRebuild.Infrastructure.Commercial;

public sealed class ComplianceService(
    PaperRebuildDbContext dbContext,
    IUserProfileService profileService,
    IBillingService billingService,
    IProjectService projectService,
    ITeamCollaborationService teamService,
    IExternalApiKeyService apiKeyService,
    IAdminGovernanceService adminService,
    IPasswordHasher<User> passwordHasher,
    IObjectStorageService objectStorage,
    ICorrelationIdAccessor correlationIdAccessor,
    TimeProvider timeProvider) : IComplianceService
{
    private static readonly JsonSerializerOptions CamelJson = ReconstructionVersionMapper.CamelJson;

    public async Task<ComplianceDataExportDto> ExportPersonalDataAsync(Guid userId, CancellationToken cancellationToken)
    {
        var profile = await profileService.GetProfileAsync(userId, cancellationToken);
        var billing = await billingService.GetBillingDashboardAsync(userId, cancellationToken);
        var allProjects = new List<ProjectDetailDto>();
        var pageNum = 1;
        while (true)
        {
            var pageRes = await projectService.ListAsync(
                userId,
                new ProjectListQuery(Page: pageNum, PageSize: 100, IncludeArchived: true),
                cancellationToken);
            allProjects.AddRange(pageRes.Items);
            if (!pageRes.HasNextPage || pageRes.Items.Count == 0)
            {
                break;
            }
            pageNum += 1;
        }

        var workspaces = await teamService.ListWorkspacesAsync(userId, cancellationToken);
        var apiKeys = await apiKeyService.ListKeysAsync(userId, cancellationToken);
        var auditEvents = await adminService.ListAuditLogsAsync(userId, adminScope: false, limit: 100, cancellationToken);

        var now = timeProvider.GetUtcNow();
        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Action = "compliance.data_exported",
            EntityType = "user",
            EntityId = userId,
            MetadataJson = JsonSerializer.Serialize(new { projectCount = allProjects.Count, invoiceCount = billing.Invoices.Count }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });
        await dbContext.SaveChangesAsync(cancellationToken);

        return new ComplianceDataExportDto(
            now,
            profile,
            billing.Subscription,
            billing.Usage,
            allProjects,
            workspaces,
            billing.Invoices,
            apiKeys,
            auditEvents,
            RemovedOriginalSecretsCount: apiKeys.Count);
    }

    public async Task<AccountDeletionReceiptDto> DeleteAccountAsync(
        Guid userId,
        DeleteAccountRequest request,
        CancellationToken cancellationToken)
    {
        var user = await dbContext.Users
            .SingleOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw new NotFoundException("User", userId);

        if (!string.Equals(user.Email, (request.ConfirmEmail ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new DomainValidationException("Confirmation email does not match your account email.");
        }

        if (passwordHasher.VerifyHashedPassword(user, user.PasswordHash, request.Password ?? string.Empty) == PasswordVerificationResult.Failed)
        {
            throw new UnauthorizedException("Invalid password confirmation for account deletion.");
        }

        var ownedProjectIds = await dbContext.Projects
            .Where(p => p.UserId == userId)
            .Select(p => p.Id)
            .ToListAsync(cancellationToken);

        var keysToDelete = new HashSet<string>(StringComparer.Ordinal);
        if (ownedProjectIds.Count > 0)
        {
            var uploadKeys = await dbContext.Uploads
                .Where(u => ownedProjectIds.Contains(u.ProjectId))
                .Select(u => new { u.StorageKey, u.WorkingStorageKey, u.SegmentationOverlayStorageKey })
                .ToListAsync(cancellationToken);
            foreach (var u in uploadKeys)
            {
                if (!string.IsNullOrWhiteSpace(u.StorageKey)) keysToDelete.Add(u.StorageKey);
                if (!string.IsNullOrWhiteSpace(u.WorkingStorageKey)) keysToDelete.Add(u.WorkingStorageKey);
                if (!string.IsNullOrWhiteSpace(u.SegmentationOverlayStorageKey)) keysToDelete.Add(u.SegmentationOverlayStorageKey);
            }

            var fragKeys = await dbContext.Fragments
                .Where(f => ownedProjectIds.Contains(f.Page.ProjectId))
                .Select(f => new { f.ImageStorageKey, f.MaskStorageKey })
                .ToListAsync(cancellationToken);
            foreach (var f in fragKeys)
            {
                if (!string.IsNullOrWhiteSpace(f.ImageStorageKey)) keysToDelete.Add(f.ImageStorageKey);
                if (!string.IsNullOrWhiteSpace(f.MaskStorageKey)) keysToDelete.Add(f.MaskStorageKey);
            }

            var verKeys = await dbContext.ReconstructionVersions
                .Where(v => ownedProjectIds.Contains(v.Job.Page.ProjectId))
                .Select(v => new { v.OriginalOutputStorageKey, v.EnhancedOutputStorageKey })
                .ToListAsync(cancellationToken);
            foreach (var v in verKeys)
            {
                if (!string.IsNullOrWhiteSpace(v.OriginalOutputStorageKey)) keysToDelete.Add(v.OriginalOutputStorageKey);
                if (!string.IsNullOrWhiteSpace(v.EnhancedOutputStorageKey)) keysToDelete.Add(v.EnhancedOutputStorageKey);
            }

            var expKeys = await dbContext.ExportedFiles
                .Where(e => ownedProjectIds.Contains(e.ProjectId))
                .Select(e => e.StorageKey)
                .ToListAsync(cancellationToken);
            foreach (var ek in expKeys)
            {
                if (!string.IsNullOrWhiteSpace(ek)) keysToDelete.Add(ek);
            }
        }

        foreach (var storageKey in keysToDelete)
        {
            await objectStorage.DeleteObjectAsync(storageKey, cancellationToken);
        }

        var refreshCount = await dbContext.RefreshTokens.CountAsync(r => r.UserId == userId, cancellationToken);
        var keyCount = await dbContext.ExternalApiKeys.CountAsync(k => k.UserId == userId, cancellationToken);

        var ownedProjects = await dbContext.Projects
            .Where(p => ownedProjectIds.Contains(p.Id))
            .ToListAsync(cancellationToken);
        dbContext.Projects.RemoveRange(ownedProjects);

        var emailHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(user.Email)));
        var now = timeProvider.GetUtcNow();

        dbContext.Users.Remove(user);
        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = null,
            ProjectId = null,
            Action = "compliance.account_deleted",
            EntityType = "user",
            EntityId = userId,
            MetadataJson = JsonSerializer.Serialize(new
            {
                anonymizedEmailHash = emailHash,
                deletedProjectsCount = ownedProjectIds.Count,
                deletedStorageObjectsCount = keysToDelete.Count
            }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);

        return new AccountDeletionReceiptDto(
            userId,
            emailHash,
            ownedProjectIds.Count,
            keysToDelete.Count,
            refreshCount + keyCount,
            now);
    }
}
