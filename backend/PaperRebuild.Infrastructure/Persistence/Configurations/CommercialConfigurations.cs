using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PaperRebuild.Domain.Entities;

namespace PaperRebuild.Infrastructure.Persistence.Configurations;

public sealed class UserSubscriptionConfiguration : IEntityTypeConfiguration<UserSubscription>
{
    public void Configure(EntityTypeBuilder<UserSubscription> builder)
    {
        builder.ToTable("user_subscriptions");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        builder.Property(x => x.UserId).HasColumnName("user_id").IsRequired();
        builder.Property(x => x.PlanCode).HasColumnName("plan_code").HasMaxLength(32).HasDefaultValue("free").IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(32).HasDefaultValue("active").IsRequired();
        builder.Property(x => x.Provider).HasColumnName("provider").HasMaxLength(48).HasDefaultValue("stripe_compatible").IsRequired();
        builder.Property(x => x.ProviderCustomerId).HasColumnName("provider_customer_id").HasMaxLength(128).HasDefaultValue("").IsRequired();
        builder.Property(x => x.ProviderSubscriptionId).HasColumnName("provider_subscription_id").HasMaxLength(128);
        builder.Property(x => x.MonthlyPriceCents).HasColumnName("monthly_price_cents").HasDefaultValue(0).IsRequired();
        builder.Property(x => x.CurrentPeriodStart).HasColumnName("current_period_start").IsRequired();
        builder.Property(x => x.CurrentPeriodEnd).HasColumnName("current_period_end").IsRequired();
        builder.Property(x => x.CancelAtPeriodEnd).HasColumnName("cancel_at_period_end").HasDefaultValue(false).IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("NOW()").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasDefaultValueSql("NOW()").IsRequired();

        builder.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => x.UserId).IsUnique().HasDatabaseName("ux_user_subscriptions_user_id");
    }
}

public sealed class UsageMeterEventConfiguration : IEntityTypeConfiguration<UsageMeterEvent>
{
    public void Configure(EntityTypeBuilder<UsageMeterEvent> builder)
    {
        builder.ToTable("usage_meter_events");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        builder.Property(x => x.UserId).HasColumnName("user_id").IsRequired();
        builder.Property(x => x.ProjectId).HasColumnName("project_id");
        builder.Property(x => x.MetricType).HasColumnName("metric_type").HasMaxLength(48).IsRequired();
        builder.Property(x => x.Quantity).HasColumnName("quantity").IsRequired();
        builder.Property(x => x.ResourceId).HasColumnName("resource_id").HasMaxLength(128);
        builder.Property(x => x.MetadataJson).HasColumnName("metadata_json").HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb").IsRequired();
        builder.Property(x => x.RecordedAt).HasColumnName("recorded_at").HasDefaultValueSql("NOW()").IsRequired();

        builder.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(x => x.Project).WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(x => new { x.UserId, x.MetricType, x.RecordedAt }).HasDatabaseName("ix_usage_meter_events_user_metric");
    }
}

public sealed class BillingInvoiceConfiguration : IEntityTypeConfiguration<BillingInvoice>
{
    public void Configure(EntityTypeBuilder<BillingInvoice> builder)
    {
        builder.ToTable("billing_invoices");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        builder.Property(x => x.UserId).HasColumnName("user_id").IsRequired();
        builder.Property(x => x.SubscriptionId).HasColumnName("subscription_id").IsRequired();
        builder.Property(x => x.PlanCode).HasColumnName("plan_code").HasMaxLength(32).IsRequired();
        builder.Property(x => x.AmountCents).HasColumnName("amount_cents").IsRequired();
        builder.Property(x => x.Currency).HasColumnName("currency").HasMaxLength(8).HasDefaultValue("USD").IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(32).HasDefaultValue("pending").IsRequired();
        builder.Property(x => x.ProviderCheckoutId).HasColumnName("provider_checkout_id").HasMaxLength(128).HasDefaultValue("").IsRequired();
        builder.Property(x => x.ProviderInvoiceId).HasColumnName("provider_invoice_id").HasMaxLength(128);
        builder.Property(x => x.ReconciledByWebhookEventId).HasColumnName("reconciled_by_webhook_event_id").HasMaxLength(128);
        builder.Property(x => x.ReconciledAt).HasColumnName("reconciled_at");
        builder.Property(x => x.IssuedAt).HasColumnName("issued_at").HasDefaultValueSql("NOW()").IsRequired();
        builder.Property(x => x.PaidAt).HasColumnName("paid_at");

        builder.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(x => x.Subscription).WithMany().HasForeignKey(x => x.SubscriptionId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => x.ProviderCheckoutId).HasDatabaseName("ix_billing_invoices_checkout_id");
        builder.HasIndex(x => x.UserId).HasDatabaseName("ix_billing_invoices_user_id");
    }
}

public sealed class BillingWebhookEventConfiguration : IEntityTypeConfiguration<BillingWebhookEvent>
{
    public void Configure(EntityTypeBuilder<BillingWebhookEvent> builder)
    {
        builder.ToTable("billing_webhook_events");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        builder.Property(x => x.ProviderEventId).HasColumnName("provider_event_id").HasMaxLength(128).IsRequired();
        builder.Property(x => x.EventType).HasColumnName("event_type").HasMaxLength(64).IsRequired();
        builder.Property(x => x.PayloadJson).HasColumnName("payload_json").HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb").IsRequired();
        builder.Property(x => x.SignatureVerified).HasColumnName("signature_verified").IsRequired();
        builder.Property(x => x.ProcessingStatus).HasColumnName("processing_status").HasMaxLength(32).HasDefaultValue("processed").IsRequired();
        builder.Property(x => x.ErrorMessage).HasColumnName("error_message");
        builder.Property(x => x.ReceivedAt).HasColumnName("received_at").HasDefaultValueSql("NOW()").IsRequired();
        builder.Property(x => x.ProcessedAt).HasColumnName("processed_at").HasDefaultValueSql("NOW()").IsRequired();

        builder.HasIndex(x => x.ProviderEventId).IsUnique().HasDatabaseName("ux_billing_webhook_events_event_id");
    }
}

public sealed class TeamWorkspaceConfiguration : IEntityTypeConfiguration<TeamWorkspace>
{
    public void Configure(EntityTypeBuilder<TeamWorkspace> builder)
    {
        builder.ToTable("team_workspaces");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        builder.Property(x => x.Name).HasColumnName("name").HasMaxLength(160).IsRequired();
        builder.Property(x => x.Slug).HasColumnName("slug").HasMaxLength(120).IsRequired();
        builder.Property(x => x.OwnerUserId).HasColumnName("owner_user_id").IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("NOW()").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasDefaultValueSql("NOW()").IsRequired();

        builder.HasOne(x => x.OwnerUser).WithMany().HasForeignKey(x => x.OwnerUserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => x.Slug).IsUnique().HasDatabaseName("ux_team_workspaces_slug");
    }
}

public sealed class TeamMemberConfiguration : IEntityTypeConfiguration<TeamMember>
{
    public void Configure(EntityTypeBuilder<TeamMember> builder)
    {
        builder.ToTable("team_members");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        builder.Property(x => x.WorkspaceId).HasColumnName("workspace_id").IsRequired();
        builder.Property(x => x.UserId).HasColumnName("user_id").IsRequired();
        builder.Property(x => x.Role).HasColumnName("role").HasMaxLength(32).HasDefaultValue("Viewer").IsRequired();
        builder.Property(x => x.JoinedAt).HasColumnName("joined_at").HasDefaultValueSql("NOW()").IsRequired();

        builder.HasOne(x => x.Workspace).WithMany(w => w.Members).HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => new { x.WorkspaceId, x.UserId }).IsUnique().HasDatabaseName("ux_team_members_workspace_user");
    }
}

public sealed class TeamInvitationConfiguration : IEntityTypeConfiguration<TeamInvitation>
{
    public void Configure(EntityTypeBuilder<TeamInvitation> builder)
    {
        builder.ToTable("team_invitations");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        builder.Property(x => x.WorkspaceId).HasColumnName("workspace_id").IsRequired();
        builder.Property(x => x.InvitedEmail).HasColumnName("invited_email").HasMaxLength(320).IsRequired();
        builder.Property(x => x.Role).HasColumnName("role").HasMaxLength(32).HasDefaultValue("Viewer").IsRequired();
        builder.Property(x => x.TokenHash).HasColumnName("token_hash").HasMaxLength(128).IsRequired();
        builder.Property(x => x.InvitedByUserId).HasColumnName("invited_by_user_id").IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(32).HasDefaultValue("Pending").IsRequired();
        builder.Property(x => x.ExpiresAt).HasColumnName("expires_at").IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("NOW()").IsRequired();
        builder.Property(x => x.AcceptedAt).HasColumnName("accepted_at");

        builder.HasOne(x => x.Workspace).WithMany(w => w.Invitations).HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(x => x.InvitedByUser).WithMany().HasForeignKey(x => x.InvitedByUserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => x.TokenHash).IsUnique().HasDatabaseName("ux_team_invitations_token_hash");
    }
}

public sealed class ProjectShareConfiguration : IEntityTypeConfiguration<ProjectShare>
{
    public void Configure(EntityTypeBuilder<ProjectShare> builder)
    {
        builder.ToTable("project_shares");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        builder.Property(x => x.ProjectId).HasColumnName("project_id").IsRequired();
        builder.Property(x => x.WorkspaceId).HasColumnName("workspace_id").IsRequired();
        builder.Property(x => x.SharedByUserId).HasColumnName("shared_by_user_id").IsRequired();
        builder.Property(x => x.MinimumRole).HasColumnName("minimum_role").HasMaxLength(32).HasDefaultValue("Viewer").IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("NOW()").IsRequired();

        builder.HasOne(x => x.Project).WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(x => x.Workspace).WithMany(w => w.SharedProjects).HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(x => x.SharedByUser).WithMany().HasForeignKey(x => x.SharedByUserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => new { x.ProjectId, x.WorkspaceId }).IsUnique().HasDatabaseName("ux_project_shares_project_workspace");
    }
}

public sealed class ReviewAssignmentConfiguration : IEntityTypeConfiguration<ReviewAssignment>
{
    public void Configure(EntityTypeBuilder<ReviewAssignment> builder)
    {
        builder.ToTable("review_assignments");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        builder.Property(x => x.ProjectId).HasColumnName("project_id").IsRequired();
        builder.Property(x => x.PageId).HasColumnName("page_id");
        builder.Property(x => x.AssigneeUserId).HasColumnName("assignee_user_id").IsRequired();
        builder.Property(x => x.AssignedByUserId).HasColumnName("assigned_by_user_id").IsRequired();
        builder.Property(x => x.Title).HasColumnName("title").HasMaxLength(200).IsRequired();
        builder.Property(x => x.Notes).HasColumnName("notes");
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(32).HasDefaultValue("Pending").IsRequired();
        builder.Property(x => x.DecisionNote).HasColumnName("decision_note");
        builder.Property(x => x.DueAt).HasColumnName("due_at");
        builder.Property(x => x.ReviewedAt).HasColumnName("reviewed_at");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("NOW()").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasDefaultValueSql("NOW()").IsRequired();

        builder.HasOne(x => x.Project).WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(x => x.Page).WithMany().HasForeignKey(x => x.PageId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne(x => x.AssigneeUser).WithMany().HasForeignKey(x => x.AssigneeUserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(x => x.AssignedByUser).WithMany().HasForeignKey(x => x.AssignedByUserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => x.ProjectId).HasDatabaseName("ix_review_assignments_project_id");
    }
}

public sealed class ExternalApiKeyConfiguration : IEntityTypeConfiguration<ExternalApiKey>
{
    public void Configure(EntityTypeBuilder<ExternalApiKey> builder)
    {
        builder.ToTable("external_api_keys");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        builder.Property(x => x.UserId).HasColumnName("user_id").IsRequired();
        builder.Property(x => x.Name).HasColumnName("name").HasMaxLength(120).IsRequired();
        builder.Property(x => x.KeyPrefix).HasColumnName("key_prefix").HasMaxLength(32).IsRequired();
        builder.Property(x => x.KeyHash).HasColumnName("key_hash").HasMaxLength(128).IsRequired();
        builder.Property(x => x.ScopesJson).HasColumnName("scopes_json").HasColumnType("jsonb").HasDefaultValueSql("'[]'::jsonb").IsRequired();
        builder.Property(x => x.RateLimitPerMinute).HasColumnName("rate_limit_per_minute").HasDefaultValue(60).IsRequired();
        builder.Property(x => x.RequestsUsedTotal).HasColumnName("requests_used_total").HasDefaultValue(0L).IsRequired();
        builder.Property(x => x.RequestsWindowCount).HasColumnName("requests_window_count").HasDefaultValue(0).IsRequired();
        builder.Property(x => x.WindowResetAt).HasColumnName("window_reset_at").IsRequired();
        builder.Property(x => x.LastUsedAt).HasColumnName("last_used_at");
        builder.Property(x => x.ExpiresAt).HasColumnName("expires_at");
        builder.Property(x => x.RevokedAt).HasColumnName("revoked_at");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("NOW()").IsRequired();

        builder.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => x.KeyHash).IsUnique().HasDatabaseName("ux_external_api_keys_key_hash");
        builder.HasIndex(x => x.UserId).HasDatabaseName("ix_external_api_keys_user_id");
    }
}

public sealed class AbuseReportConfiguration : IEntityTypeConfiguration<AbuseReport>
{
    public void Configure(EntityTypeBuilder<AbuseReport> builder)
    {
        builder.ToTable("abuse_reports");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        builder.Property(x => x.ReporterUserId).HasColumnName("reporter_user_id");
        builder.Property(x => x.TargetUserId).HasColumnName("target_user_id");
        builder.Property(x => x.TargetProjectId).HasColumnName("target_project_id");
        builder.Property(x => x.Category).HasColumnName("category").HasMaxLength(48).HasDefaultValue("other").IsRequired();
        builder.Property(x => x.Description).HasColumnName("description").IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(32).HasDefaultValue("Open").IsRequired();
        builder.Property(x => x.ResolutionAction).HasColumnName("resolution_action");
        builder.Property(x => x.ReviewedByAdminUserId).HasColumnName("reviewed_by_admin_user_id");
        builder.Property(x => x.ReviewedAt).HasColumnName("reviewed_at");
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("NOW()").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasDefaultValueSql("NOW()").IsRequired();

        builder.HasOne(x => x.ReporterUser).WithMany().HasForeignKey(x => x.ReporterUserId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne(x => x.TargetUser).WithMany().HasForeignKey(x => x.TargetUserId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne(x => x.TargetProject).WithMany().HasForeignKey(x => x.TargetProjectId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne(x => x.ReviewedByAdminUser).WithMany().HasForeignKey(x => x.ReviewedByAdminUserId).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(x => x.Status).HasDatabaseName("ix_abuse_reports_status");
    }
}
