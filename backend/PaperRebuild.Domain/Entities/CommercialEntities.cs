namespace PaperRebuild.Domain.Entities;

public sealed class UserSubscription
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string PlanCode { get; set; } = "free";
    public string Status { get; set; } = "active";
    public string Provider { get; set; } = "stripe_compatible";
    public string ProviderCustomerId { get; set; } = string.Empty;
    public string? ProviderSubscriptionId { get; set; }
    public int MonthlyPriceCents { get; set; }
    public DateTimeOffset CurrentPeriodStart { get; set; }
    public DateTimeOffset CurrentPeriodEnd { get; set; }
    public bool CancelAtPeriodEnd { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public User User { get; set; } = null!;
}

public sealed class UsageMeterEvent
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public Guid? ProjectId { get; set; }
    public string MetricType { get; set; } = string.Empty;
    public long Quantity { get; set; }
    public string? ResourceId { get; set; }
    public string MetadataJson { get; set; } = "{}";
    public DateTimeOffset RecordedAt { get; set; }

    public User User { get; set; } = null!;
    public Project? Project { get; set; }
}

public sealed class BillingInvoice
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public Guid SubscriptionId { get; set; }
    public string PlanCode { get; set; } = "free";
    public int AmountCents { get; set; }
    public string Currency { get; set; } = "USD";
    public string Status { get; set; } = "pending";
    public string ProviderCheckoutId { get; set; } = string.Empty;
    public string? ProviderInvoiceId { get; set; }
    public string? ReconciledByWebhookEventId { get; set; }
    public DateTimeOffset? ReconciledAt { get; set; }
    public DateTimeOffset IssuedAt { get; set; }
    public DateTimeOffset? PaidAt { get; set; }

    public User User { get; set; } = null!;
    public UserSubscription Subscription { get; set; } = null!;
}

public sealed class BillingWebhookEvent
{
    public Guid Id { get; set; }
    public string ProviderEventId { get; set; } = string.Empty;
    public string EventType { get; set; } = string.Empty;
    public string PayloadJson { get; set; } = "{}";
    public bool SignatureVerified { get; set; }
    public string ProcessingStatus { get; set; } = "processed";
    public string? ErrorMessage { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
    public DateTimeOffset ProcessedAt { get; set; }
}

public sealed class TeamWorkspace
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Slug { get; set; } = string.Empty;
    public Guid OwnerUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public User OwnerUser { get; set; } = null!;
    public ICollection<TeamMember> Members { get; set; } = new List<TeamMember>();
    public ICollection<TeamInvitation> Invitations { get; set; } = new List<TeamInvitation>();
    public ICollection<ProjectShare> SharedProjects { get; set; } = new List<ProjectShare>();
}

public sealed class TeamMember
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid UserId { get; set; }
    public string Role { get; set; } = "Viewer";
    public DateTimeOffset JoinedAt { get; set; }

    public TeamWorkspace Workspace { get; set; } = null!;
    public User User { get; set; } = null!;
}

public sealed class TeamInvitation
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public string InvitedEmail { get; set; } = string.Empty;
    public string Role { get; set; } = "Viewer";
    public string TokenHash { get; set; } = string.Empty;
    public Guid InvitedByUserId { get; set; }
    public string Status { get; set; } = "Pending";
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? AcceptedAt { get; set; }

    public TeamWorkspace Workspace { get; set; } = null!;
    public User InvitedByUser { get; set; } = null!;
}

public sealed class ProjectShare
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid SharedByUserId { get; set; }
    public string MinimumRole { get; set; } = "Viewer";
    public DateTimeOffset CreatedAt { get; set; }

    public Project Project { get; set; } = null!;
    public TeamWorkspace Workspace { get; set; } = null!;
    public User SharedByUser { get; set; } = null!;
}

public sealed class ReviewAssignment
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid? PageId { get; set; }
    public Guid AssigneeUserId { get; set; }
    public Guid AssignedByUserId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Notes { get; set; }
    public string Status { get; set; } = "Pending";
    public string? DecisionNote { get; set; }
    public DateTimeOffset? DueAt { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public Project Project { get; set; } = null!;
    public DocumentPage? Page { get; set; }
    public User AssigneeUser { get; set; } = null!;
    public User AssignedByUser { get; set; } = null!;
}

public sealed class ExternalApiKey
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string KeyPrefix { get; set; } = string.Empty;
    public string KeyHash { get; set; } = string.Empty;
    public string ScopesJson { get; set; } = "[]";
    public int RateLimitPerMinute { get; set; } = 60;
    public long RequestsUsedTotal { get; set; }
    public int RequestsWindowCount { get; set; }
    public DateTimeOffset WindowResetAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public User User { get; set; } = null!;
}

public sealed class AbuseReport
{
    public Guid Id { get; set; }
    public Guid? ReporterUserId { get; set; }
    public Guid? TargetUserId { get; set; }
    public Guid? TargetProjectId { get; set; }
    public string Category { get; set; } = "other";
    public string Description { get; set; } = string.Empty;
    public string Status { get; set; } = "Open";
    public string? ResolutionAction { get; set; }
    public Guid? ReviewedByAdminUserId { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public User? ReporterUser { get; set; }
    public User? TargetUser { get; set; }
    public Project? TargetProject { get; set; }
    public User? ReviewedByAdminUser { get; set; }
}
