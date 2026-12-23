namespace PaperRebuild.Application.DTOs;

public sealed record PlanEntitlementDto(
    long MaxStorageBytes,
    int MaxPagesPerMonth,
    int MaxAiOperationsPerMonth,
    int MaxExportsPerMonth,
    int MaxTeamMembers,
    int MaxApiKeys,
    bool SearchablePdfEnabled,
    bool GroundedQaEnabled,
    bool AiRestorationEnabled,
    bool BatchScaleEnabled,
    bool PriorityQueueEnabled);

public sealed record PlanCatalogItemDto(
    string PlanCode,
    string Name,
    int MonthlyPriceCents,
    string Currency,
    string Description,
    PlanEntitlementDto Entitlements);

public sealed record UserSubscriptionDto(
    Guid Id,
    Guid UserId,
    string PlanCode,
    string PlanName,
    string Status,
    string Provider,
    string ProviderCustomerId,
    string? ProviderSubscriptionId,
    int MonthlyPriceCents,
    DateTimeOffset CurrentPeriodStart,
    DateTimeOffset CurrentPeriodEnd,
    bool CancelAtPeriodEnd,
    PlanEntitlementDto Entitlements);

public sealed record UsageSummaryDto(
    long StorageBytesUsed,
    int PagesProcessedThisMonth,
    int AiOperationsThisMonth,
    int ExportsThisMonth,
    int ApiRequestsThisMonth,
    int ActiveApiKeysCount,
    int TeamMembersCount);

public sealed record BillingInvoiceDto(
    Guid Id,
    string PlanCode,
    int AmountCents,
    string Currency,
    string Status,
    string ProviderCheckoutId,
    string? ProviderInvoiceId,
    string? ReconciledByWebhookEventId,
    DateTimeOffset? ReconciledAt,
    DateTimeOffset IssuedAt,
    DateTimeOffset? PaidAt);

public sealed record BillingDashboardDto(
    UserSubscriptionDto Subscription,
    UsageSummaryDto Usage,
    IReadOnlyList<PlanCatalogItemDto> AvailablePlans,
    IReadOnlyList<BillingInvoiceDto> Invoices);

public sealed record CreateCheckoutRequest(string PlanCode);

public sealed record CheckoutSessionDto(
    Guid InvoiceId,
    string CheckoutId,
    string PlanCode,
    int AmountCents,
    string Currency,
    string Status,
    string Provider,
    string SessionUrl);

public sealed record BillingWebhookReceiptDto(
    string EventId,
    string EventType,
    bool SignatureVerified,
    string ProcessingStatus,
    bool DuplicateIgnored,
    Guid? ReconciledInvoiceId,
    string? UpdatedPlanCode,
    DateTimeOffset ProcessedAt);

public sealed record BillingReconciliationReportDto(
    int TotalInvoices,
    int PaidInvoices,
    int ReconciledInvoices,
    int UnreconciledPaidInvoices,
    int VerifiedWebhookEventsCount,
    int DuplicateEventsIgnoredCount,
    bool IsBalanced,
    DateTimeOffset GeneratedAt);

public sealed record CreateWorkspaceRequest(string Name);

public sealed record InviteTeamMemberRequest(string Email, string Role = "Viewer");

public sealed record AcceptInvitationRequest(string Token);

public sealed record UpdateMemberRoleRequest(string Role);

public sealed record ShareProjectRequest(Guid WorkspaceId, string MinimumRole = "Viewer");

public sealed record TeamMemberDto(
    Guid Id,
    Guid UserId,
    string Email,
    string? DisplayName,
    string Role,
    DateTimeOffset JoinedAt);

public sealed record TeamInvitationDto(
    Guid Id,
    Guid WorkspaceId,
    string WorkspaceName,
    string InvitedEmail,
    string Role,
    string Status,
    DateTimeOffset ExpiresAt,
    DateTimeOffset CreatedAt,
    string? DevInviteToken = null);

public sealed record TeamWorkspaceDto(
    Guid Id,
    string Name,
    string Slug,
    Guid OwnerUserId,
    string MyRole,
    IReadOnlyList<TeamMemberDto> Members,
    IReadOnlyList<TeamInvitationDto> PendingInvitations,
    DateTimeOffset CreatedAt);

public sealed record ProjectShareDto(
    Guid Id,
    Guid ProjectId,
    Guid WorkspaceId,
    string WorkspaceName,
    string MinimumRole,
    DateTimeOffset CreatedAt);

public sealed record CreateReviewAssignmentRequest(
    Guid AssigneeUserId,
    Guid? PageId,
    string Title,
    string? Notes = null,
    DateTimeOffset? DueAt = null);

public sealed record UpdateReviewStatusRequest(
    string Status,
    string? DecisionNote = null);

public sealed record ReviewAssignmentDto(
    Guid Id,
    Guid ProjectId,
    Guid? PageId,
    Guid AssigneeUserId,
    string AssigneeEmail,
    Guid AssignedByUserId,
    string Title,
    string? Notes,
    string Status,
    string? DecisionNote,
    DateTimeOffset? DueAt,
    DateTimeOffset? ReviewedAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record AdminOverviewDto(
    int TotalUsers,
    int ActiveUsers,
    int SuspendedUsers,
    int FlaggedUsers,
    int TotalProjects,
    int TotalJobs,
    int FailedJobs,
    long TotalStorageBytes,
    int ActivePaidSubscriptions,
    long MonthlyRecurringRevenueCents,
    int OpenAbuseReports,
    DateTimeOffset GeneratedAt);

public sealed record AdminUserSummaryDto(
    Guid Id,
    string Email,
    string? DisplayName,
    string PlatformRole,
    bool IsActive,
    bool IsAbuseFlagged,
    string? AbuseNotes,
    string PlanCode,
    int ProjectCount,
    long StorageBytesUsed,
    DateTimeOffset CreatedAt);

public sealed record AdminUpdateUserRequest(
    bool? IsActive = null,
    string? PlatformRole = null,
    bool? IsAbuseFlagged = null,
    string? AbuseNotes = null);

public sealed record AdminProjectSummaryDto(
    Guid Id,
    string Name,
    Guid OwnerUserId,
    string OwnerEmail,
    string Status,
    int PageCount,
    long StorageBytesUsed,
    DateTimeOffset UpdatedAt);

public sealed record AdminJobSummaryDto(
    Guid Id,
    Guid PageId,
    Guid ProjectId,
    string JobType,
    string Status,
    int ProgressPercent,
    string? ErrorMessage,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt);

public sealed record CreateAbuseReportRequest(
    Guid? TargetUserId,
    Guid? TargetProjectId,
    string Category,
    string Description);

public sealed record ResolveAbuseReportRequest(
    string Status,
    string ResolutionAction,
    bool SuspendTargetUser = false);

public sealed record AbuseReportDto(
    Guid Id,
    Guid? ReporterUserId,
    Guid? TargetUserId,
    Guid? TargetProjectId,
    string Category,
    string Description,
    string Status,
    string? ResolutionAction,
    Guid? ReviewedByAdminUserId,
    DateTimeOffset? ReviewedAt,
    DateTimeOffset CreatedAt);

public sealed record AuditLogEntryDto(
    Guid Id,
    Guid? UserId,
    Guid? ProjectId,
    string Action,
    string EntityType,
    Guid? EntityId,
    string MetadataJson,
    string? CorrelationId,
    DateTimeOffset CreatedAt);

public sealed record UsageAnalyticsPointDto(
    string MetricType,
    long TotalQuantity,
    int EventCount);

public sealed record UsageAnalyticsReportDto(
    DateTimeOffset PeriodStart,
    DateTimeOffset PeriodEnd,
    UsageSummaryDto CurrentUsage,
    IReadOnlyList<UsageAnalyticsPointDto> Breakdown);

public sealed record CreateApiKeyRequest(
    string Name,
    IReadOnlyList<string>? Scopes = null,
    int RateLimitPerMinute = 60,
    int? ExpiresInDays = null);

public sealed record ExternalApiKeyDto(
    Guid Id,
    string Name,
    string KeyPrefix,
    IReadOnlyList<string> Scopes,
    int RateLimitPerMinute,
    long RequestsUsedTotal,
    DateTimeOffset? LastUsedAt,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset? RevokedAt,
    DateTimeOffset CreatedAt);

public sealed record CreateApiKeyResponse(
    ExternalApiKeyDto ApiKey,
    string PlaintextSecretKey);

public sealed record ApiDocsEndpointDto(
    string Method,
    string Path,
    string AuthMode,
    string RequiredScope,
    string Description);

public sealed record ApiDocsSummaryDto(
    string Version,
    string AuthHeader,
    string BearerHeader,
    string WebhookSignatureHeader,
    IReadOnlyList<string> AvailableScopes,
    IReadOnlyList<ApiDocsEndpointDto> Endpoints);

public sealed record ComplianceDataExportDto(
    DateTimeOffset ExportedAt,
    UserDto Profile,
    UserSubscriptionDto Subscription,
    UsageSummaryDto Usage,
    IReadOnlyList<ProjectDetailDto> Projects,
    IReadOnlyList<TeamWorkspaceDto> Workspaces,
    IReadOnlyList<BillingInvoiceDto> Invoices,
    IReadOnlyList<ExternalApiKeyDto> ApiKeys,
    IReadOnlyList<AuditLogEntryDto> RecentAuditEvents,
    int RemovedOriginalSecretsCount);

public sealed record DeleteAccountRequest(
    string ConfirmEmail,
    string Password);

public sealed record AccountDeletionReceiptDto(
    Guid DeletedUserId,
    string AnonymizedEmailHash,
    int DeletedProjectsCount,
    int DeletedStorageObjectsCount,
    int RevokedTokensAndKeysCount,
    DateTimeOffset DeletedAt);
