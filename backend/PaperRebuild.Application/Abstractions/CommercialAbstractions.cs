using PaperRebuild.Application.DTOs;

namespace PaperRebuild.Application.Abstractions;

public interface IBillingService
{
    IReadOnlyList<PlanCatalogItemDto> GetPlanCatalog();
    Task<BillingDashboardDto> GetBillingDashboardAsync(Guid userId, CancellationToken cancellationToken);
    Task<CheckoutSessionDto> CreateCheckoutAsync(Guid userId, CreateCheckoutRequest request, CancellationToken cancellationToken);
    Task<BillingWebhookReceiptDto> HandleVerifiedWebhookAsync(string rawBody, string? signatureHeader, CancellationToken cancellationToken);
    Task<BillingReconciliationReportDto> GetReconciliationReportAsync(Guid? userId, CancellationToken cancellationToken);
    Task RecordUsageAsync(Guid userId, Guid? projectId, string metricType, long quantity, string? resourceId, CancellationToken cancellationToken);
    Task EnsureFeatureEntitledAsync(Guid userId, string featureKey, CancellationToken cancellationToken);
}

public interface ITeamCollaborationService
{
    Task<IReadOnlyList<TeamWorkspaceDto>> ListWorkspacesAsync(Guid userId, CancellationToken cancellationToken);
    Task<TeamWorkspaceDto> CreateWorkspaceAsync(Guid userId, CreateWorkspaceRequest request, CancellationToken cancellationToken);
    Task<TeamInvitationDto> InviteMemberAsync(Guid userId, Guid workspaceId, InviteTeamMemberRequest request, CancellationToken cancellationToken);
    Task<TeamWorkspaceDto> AcceptInvitationAsync(Guid userId, AcceptInvitationRequest request, CancellationToken cancellationToken);
    Task<TeamMemberDto> UpdateMemberRoleAsync(Guid userId, Guid workspaceId, Guid memberUserId, UpdateMemberRoleRequest request, CancellationToken cancellationToken);
    Task<IReadOnlyList<ProjectShareDto>> ListProjectSharesAsync(Guid userId, Guid projectId, CancellationToken cancellationToken);
    Task<ProjectShareDto> ShareProjectAsync(Guid userId, Guid projectId, ShareProjectRequest request, CancellationToken cancellationToken);
    Task UnshareProjectAsync(Guid userId, Guid projectId, Guid workspaceId, CancellationToken cancellationToken);
    Task<IReadOnlyList<ReviewAssignmentDto>> ListReviewAssignmentsAsync(Guid userId, Guid projectId, CancellationToken cancellationToken);
    Task<ReviewAssignmentDto> CreateReviewAssignmentAsync(Guid userId, Guid projectId, CreateReviewAssignmentRequest request, CancellationToken cancellationToken);
    Task<ReviewAssignmentDto> UpdateReviewStatusAsync(Guid userId, Guid projectId, Guid assignmentId, UpdateReviewStatusRequest request, CancellationToken cancellationToken);
}

public interface IAdminGovernanceService
{
    Task<AdminOverviewDto> GetOverviewAsync(Guid adminUserId, CancellationToken cancellationToken);
    Task<IReadOnlyList<AdminUserSummaryDto>> ListUsersAsync(Guid adminUserId, CancellationToken cancellationToken);
    Task<AdminUserSummaryDto> UpdateUserStatusAsync(Guid adminUserId, Guid targetUserId, AdminUpdateUserRequest request, CancellationToken cancellationToken);
    Task<IReadOnlyList<AdminProjectSummaryDto>> ListProjectsAsync(Guid adminUserId, CancellationToken cancellationToken);
    Task<IReadOnlyList<AdminJobSummaryDto>> ListJobsAsync(Guid adminUserId, CancellationToken cancellationToken);
    Task<IReadOnlyList<AbuseReportDto>> ListAbuseReportsAsync(Guid adminUserId, CancellationToken cancellationToken);
    Task<AbuseReportDto> CreateAbuseReportAsync(Guid reporterUserId, CreateAbuseReportRequest request, CancellationToken cancellationToken);
    Task<AbuseReportDto> ResolveAbuseReportAsync(Guid adminUserId, Guid reportId, ResolveAbuseReportRequest request, CancellationToken cancellationToken);
    Task<IReadOnlyList<AuditLogEntryDto>> ListAuditLogsAsync(Guid requesterUserId, bool adminScope, int limit, CancellationToken cancellationToken);
    Task<UsageAnalyticsReportDto> GetUsageAnalyticsAsync(Guid userId, CancellationToken cancellationToken);
}

public interface IExternalApiKeyService
{
    Task<IReadOnlyList<ExternalApiKeyDto>> ListKeysAsync(Guid userId, CancellationToken cancellationToken);
    Task<CreateApiKeyResponse> CreateKeyAsync(Guid userId, CreateApiKeyRequest request, CancellationToken cancellationToken);
    Task RevokeKeyAsync(Guid userId, Guid keyId, CancellationToken cancellationToken);
    Task<(bool Authenticated, bool RateLimited, Guid UserId, string UserEmail, string PlatformRole, IReadOnlyList<string> Scopes)> ValidateAndConsumeKeyAsync(string rawKey, CancellationToken cancellationToken);
    ApiDocsSummaryDto GetDeveloperDocs();
}

public interface IComplianceService
{
    Task<ComplianceDataExportDto> ExportPersonalDataAsync(Guid userId, CancellationToken cancellationToken);
    Task<AccountDeletionReceiptDto> DeleteAccountAsync(Guid userId, DeleteAccountRequest request, CancellationToken cancellationToken);
}
