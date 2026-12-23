using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Entities;
using PaperRebuild.Domain.Exceptions;
using PaperRebuild.Infrastructure.Persistence;
using PaperRebuild.Infrastructure.Reconstruction;

namespace PaperRebuild.Infrastructure.Commercial;

public sealed class BillingService(
    PaperRebuildDbContext dbContext,
    IConfiguration configuration,
    ICorrelationIdAccessor correlationIdAccessor,
    TimeProvider timeProvider) : IBillingService
{
    private const string DefaultDevWebhookSecret = "whsec_paperrebuild_local_dev_secret_change_in_prod";
    private static readonly JsonSerializerOptions CamelJson = ReconstructionVersionMapper.CamelJson;

    private static readonly IReadOnlyDictionary<string, PlanCatalogItemDto> Plans =
        new Dictionary<string, PlanCatalogItemDto>(StringComparer.OrdinalIgnoreCase)
        {
            ["free"] = new(
                "free",
                "Starter",
                0,
                "USD",
                "Core reconstruction, manual editor, and basic exports for individual validation.",
                new PlanEntitlementDto(
                    MaxStorageBytes: 1L * 1024 * 1024 * 1024,
                    MaxPagesPerMonth: 50,
                    MaxAiOperationsPerMonth: 200,
                    MaxExportsPerMonth: 20,
                    MaxTeamMembers: 3,
                    MaxApiKeys: 2,
                    SearchablePdfEnabled: false,
                    GroundedQaEnabled: false,
                    AiRestorationEnabled: false,
                    BatchScaleEnabled: false,
                    PriorityQueueEnabled: false)),
            ["pro"] = new(
                "pro",
                "Pro Researcher",
                2900,
                "USD",
                "Full document intelligence, searchable PDFs, grounded Q&A, opt-in restoration, and batch scaling.",
                new PlanEntitlementDto(
                    MaxStorageBytes: 25L * 1024 * 1024 * 1024,
                    MaxPagesPerMonth: 1000,
                    MaxAiOperationsPerMonth: 5000,
                    MaxExportsPerMonth: 500,
                    MaxTeamMembers: 10,
                    MaxApiKeys: 10,
                    SearchablePdfEnabled: true,
                    GroundedQaEnabled: true,
                    AiRestorationEnabled: true,
                    BatchScaleEnabled: true,
                    PriorityQueueEnabled: false)),
            ["team"] = new(
                "team",
                "Team Enterprise",
                9900,
                "USD",
                "Multi-user workspaces, collaborative review workflows, higher API quotas, and priority processing.",
                new PlanEntitlementDto(
                    MaxStorageBytes: 250L * 1024 * 1024 * 1024,
                    MaxPagesPerMonth: 10000,
                    MaxAiOperationsPerMonth: 50000,
                    MaxExportsPerMonth: 5000,
                    MaxTeamMembers: 100,
                    MaxApiKeys: 50,
                    SearchablePdfEnabled: true,
                    GroundedQaEnabled: true,
                    AiRestorationEnabled: true,
                    BatchScaleEnabled: true,
                    PriorityQueueEnabled: true))
        };

    public IReadOnlyList<PlanCatalogItemDto> GetPlanCatalog() =>
        [Plans["free"], Plans["pro"], Plans["team"]];

    public async Task<BillingDashboardDto> GetBillingDashboardAsync(Guid userId, CancellationToken cancellationToken)
    {
        var sub = await GetOrCreateSubscriptionEntityAsync(userId, cancellationToken);
        var usage = await BuildUsageSummaryAsync(userId, cancellationToken);
        var invoices = await dbContext.BillingInvoices
            .AsNoTracking()
            .Where(i => i.UserId == userId)
            .OrderByDescending(i => i.IssuedAt)
            .Take(50)
            .ToListAsync(cancellationToken);

        return new BillingDashboardDto(
            MapSubscriptionDto(sub),
            usage,
            GetPlanCatalog(),
            invoices.Select(MapInvoiceDto).ToList());
    }

    public async Task<CheckoutSessionDto> CreateCheckoutAsync(
        Guid userId,
        CreateCheckoutRequest request,
        CancellationToken cancellationToken)
    {
        var planCode = (request.PlanCode ?? string.Empty).Trim().ToLowerInvariant();
        if (!Plans.TryGetValue(planCode, out var plan) || plan.MonthlyPriceCents <= 0)
        {
            throw new DomainValidationException("Select a valid paid subscription plan ('pro' or 'team').");
        }

        var sub = await GetOrCreateSubscriptionEntityAsync(userId, cancellationToken);
        var now = timeProvider.GetUtcNow();
        var checkoutId = $"cs_{Guid.NewGuid():N}";

        var invoice = new BillingInvoice
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            SubscriptionId = sub.Id,
            PlanCode = plan.PlanCode,
            AmountCents = plan.MonthlyPriceCents,
            Currency = plan.Currency,
            Status = "pending",
            ProviderCheckoutId = checkoutId,
            IssuedAt = now
        };
        dbContext.BillingInvoices.Add(invoice);

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Action = "billing.checkout_created",
            EntityType = "billing_invoice",
            EntityId = invoice.Id,
            MetadataJson = JsonSerializer.Serialize(new { plan.PlanCode, plan.MonthlyPriceCents, checkoutId }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);

        return new CheckoutSessionDto(
            invoice.Id,
            checkoutId,
            plan.PlanCode,
            plan.MonthlyPriceCents,
            plan.Currency,
            invoice.Status,
            sub.Provider,
            $"https://checkout.paperrebuild.local/session/{checkoutId}");
    }

    public async Task<BillingWebhookReceiptDto> HandleVerifiedWebhookAsync(
        string rawBody,
        string? signatureHeader,
        CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var secret = configuration["Billing:WebhookSecret"];
        if (string.IsNullOrWhiteSpace(secret))
        {
            secret = DefaultDevWebhookSecret;
        }

        if (!VerifyWebhookSignature(rawBody, signatureHeader, secret, now))
        {
            dbContext.AuditEvents.Add(new AuditEvent
            {
                Id = Guid.NewGuid(),
                Action = "billing.webhook_signature_rejected",
                EntityType = "billing_webhook_event",
                MetadataJson = JsonSerializer.Serialize(new { hasHeader = !string.IsNullOrWhiteSpace(signatureHeader) }, CamelJson),
                CorrelationId = correlationIdAccessor.CorrelationId,
                CreatedAt = now
            });
            await dbContext.SaveChangesAsync(cancellationToken);
            throw new UnauthorizedException("Invalid or expired billing webhook signature.");
        }

        using var doc = JsonDocument.Parse(rawBody);
        var root = doc.RootElement;
        var eventId = root.TryGetProperty("eventId", out var eid) ? eid.GetString() : null;
        var eventType = root.TryGetProperty("eventType", out var etype) ? etype.GetString() : null;
        if (string.IsNullOrWhiteSpace(eventId) || string.IsNullOrWhiteSpace(eventType))
        {
            throw new DomainValidationException("Webhook payload must include 'eventId' and 'eventType'.");
        }

        var cleanEventId = eventId.Trim();
        var cleanEventType = eventType.Trim();

        var existingEvent = await dbContext.BillingWebhookEvents
            .AsNoTracking()
            .SingleOrDefaultAsync(e => e.ProviderEventId == cleanEventId, cancellationToken);

        if (existingEvent is not null)
        {
            return new BillingWebhookReceiptDto(
                cleanEventId,
                cleanEventType,
                true,
                "ignored_duplicate",
                true,
                null,
                null,
                now);
        }

        var checkoutId = root.TryGetProperty("checkoutId", out var cid) ? cid.GetString() : null;
        var providerInvoiceId = root.TryGetProperty("providerInvoiceId", out var pi) ? pi.GetString() : null;
        var providerSubId = root.TryGetProperty("providerSubscriptionId", out var ps) ? ps.GetString() : null;
        var planCode = root.TryGetProperty("planCode", out var pc) ? pc.GetString()?.Trim().ToLowerInvariant() : null;

        BillingInvoice? invoice = null;
        if (!string.IsNullOrWhiteSpace(checkoutId))
        {
            invoice = await dbContext.BillingInvoices
                .Include(i => i.Subscription)
                .FirstOrDefaultAsync(i => i.ProviderCheckoutId == checkoutId, cancellationToken);
        }

        Guid? updatedUserId = invoice?.UserId;
        if (updatedUserId is null && root.TryGetProperty("userId", out var uidEl) && Guid.TryParse(uidEl.GetString(), out var parsedUid))
        {
            updatedUserId = parsedUid;
        }

        string? updatedPlan = null;
        if (cleanEventType is "invoice.paid" or "checkout.session.completed")
        {
            if (invoice is not null)
            {
                invoice.Status = "paid";
                invoice.ProviderInvoiceId = string.IsNullOrWhiteSpace(providerInvoiceId) ? $"in_{Guid.NewGuid():N}" : providerInvoiceId;
                invoice.ReconciledByWebhookEventId = cleanEventId;
                invoice.ReconciledAt = now;
                invoice.PaidAt = now;

                var targetPlan = Plans.TryGetValue(planCode ?? invoice.PlanCode, out var p) ? p : Plans[invoice.PlanCode];
                invoice.Subscription.PlanCode = targetPlan.PlanCode;
                invoice.Subscription.MonthlyPriceCents = targetPlan.MonthlyPriceCents;
                invoice.Subscription.Status = "active";
                invoice.Subscription.ProviderSubscriptionId = string.IsNullOrWhiteSpace(providerSubId)
                    ? $"sub_{invoice.Subscription.Id:N}"
                    : providerSubId;
                invoice.Subscription.CurrentPeriodStart = now;
                invoice.Subscription.CurrentPeriodEnd = now.AddDays(30);
                invoice.Subscription.CancelAtPeriodEnd = false;
                invoice.Subscription.UpdatedAt = now;
                updatedPlan = targetPlan.PlanCode;
            }
            else if (updatedUserId.HasValue && !string.IsNullOrWhiteSpace(planCode) && Plans.TryGetValue(planCode, out var directPlan))
            {
                var sub = await GetOrCreateSubscriptionEntityAsync(updatedUserId.Value, cancellationToken);
                sub.PlanCode = directPlan.PlanCode;
                sub.MonthlyPriceCents = directPlan.MonthlyPriceCents;
                sub.Status = "active";
                sub.ProviderSubscriptionId = string.IsNullOrWhiteSpace(providerSubId) ? $"sub_{sub.Id:N}" : providerSubId;
                sub.CurrentPeriodStart = now;
                sub.CurrentPeriodEnd = now.AddDays(30);
                sub.UpdatedAt = now;
                updatedPlan = directPlan.PlanCode;
            }
        }
        else if (cleanEventType is "invoice.payment_failed")
        {
            if (invoice is not null)
            {
                invoice.Status = "past_due";
                invoice.ReconciledByWebhookEventId = cleanEventId;
                invoice.ReconciledAt = now;
                invoice.Subscription.Status = "past_due";
                invoice.Subscription.UpdatedAt = now;
                updatedPlan = invoice.Subscription.PlanCode;
            }
        }
        else if (cleanEventType is "customer.subscription.deleted" && updatedUserId.HasValue)
        {
            var sub = await GetOrCreateSubscriptionEntityAsync(updatedUserId.Value, cancellationToken);
            sub.PlanCode = "free";
            sub.MonthlyPriceCents = 0;
            sub.Status = "canceled";
            sub.UpdatedAt = now;
            updatedPlan = "free";
        }

        dbContext.BillingWebhookEvents.Add(new BillingWebhookEvent
        {
            Id = Guid.NewGuid(),
            ProviderEventId = cleanEventId,
            EventType = cleanEventType,
            PayloadJson = rawBody,
            SignatureVerified = true,
            ProcessingStatus = "processed",
            ReceivedAt = now,
            ProcessedAt = now
        });

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = updatedUserId,
            Action = "billing.webhook_reconciled",
            EntityType = "billing_webhook_event",
            EntityId = invoice?.Id,
            MetadataJson = JsonSerializer.Serialize(new
            {
                eventId = cleanEventId,
                eventType = cleanEventType,
                reconciledInvoiceId = invoice?.Id,
                updatedPlan
            }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);

        return new BillingWebhookReceiptDto(
            cleanEventId,
            cleanEventType,
            true,
            "processed",
            false,
            invoice?.Id,
            updatedPlan,
            now);
    }

    public async Task<BillingReconciliationReportDto> GetReconciliationReportAsync(
        Guid? userId,
        CancellationToken cancellationToken)
    {
        var invQuery = dbContext.BillingInvoices.AsNoTracking();
        if (userId.HasValue)
        {
            invQuery = invQuery.Where(i => i.UserId == userId.Value);
        }

        var invoices = await invQuery.ToListAsync(cancellationToken);
        var paidCount = invoices.Count(i => i.Status == "paid");
        var reconciledCount = invoices.Count(i => i.ReconciledByWebhookEventId != null && i.Status == "paid");
        var unreconciledPaid = paidCount - reconciledCount;

        var verifiedEventsCount = await dbContext.BillingWebhookEvents
            .CountAsync(e => e.SignatureVerified, cancellationToken);
        var duplicateCount = await dbContext.BillingWebhookEvents
            .CountAsync(e => e.ProcessingStatus == "ignored_duplicate", cancellationToken);

        return new BillingReconciliationReportDto(
            invoices.Count,
            paidCount,
            reconciledCount,
            unreconciledPaid,
            verifiedEventsCount,
            duplicateCount,
            unreconciledPaid == 0,
            timeProvider.GetUtcNow());
    }

    public async Task RecordUsageAsync(
        Guid userId,
        Guid? projectId,
        string metricType,
        long quantity,
        string? resourceId,
        CancellationToken cancellationToken)
    {
        if (quantity <= 0)
        {
            return;
        }

        dbContext.UsageMeterEvents.Add(new UsageMeterEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = projectId,
            MetricType = metricType.Trim().ToLowerInvariant(),
            Quantity = quantity,
            ResourceId = resourceId,
            MetadataJson = "{}",
            RecordedAt = timeProvider.GetUtcNow()
        });
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task EnsureFeatureEntitledAsync(
        Guid userId,
        string featureKey,
        CancellationToken cancellationToken)
    {
        var sub = await GetOrCreateSubscriptionEntityAsync(userId, cancellationToken);
        var plan = ResolvePlan(sub.PlanCode);
        var allowed = featureKey switch
        {
            "searchable_pdf" => plan.Entitlements.SearchablePdfEnabled,
            "grounded_qa" => plan.Entitlements.GroundedQaEnabled,
            "ai_restoration" => plan.Entitlements.AiRestorationEnabled,
            "batch_scale" => plan.Entitlements.BatchScaleEnabled,
            _ => true
        };

        if (!allowed)
        {
            throw new ForbiddenException(
                $"Feature '{featureKey}' requires an upgraded plan (current plan: {plan.Name}).");
        }
    }

    private async Task<UserSubscription> GetOrCreateSubscriptionEntityAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        var existing = await dbContext.UserSubscriptions
            .SingleOrDefaultAsync(s => s.UserId == userId, cancellationToken);
        if (existing is not null)
        {
            return existing;
        }

        var now = timeProvider.GetUtcNow();
        var sub = new UserSubscription
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            PlanCode = "free",
            Status = "active",
            Provider = "stripe_compatible",
            ProviderCustomerId = $"cus_{userId:N}",
            MonthlyPriceCents = 0,
            CurrentPeriodStart = now,
            CurrentPeriodEnd = now.AddDays(30),
            CreatedAt = now,
            UpdatedAt = now
        };
        dbContext.UserSubscriptions.Add(sub);
        await dbContext.SaveChangesAsync(cancellationToken);
        return sub;
    }

    public async Task<UsageSummaryDto> BuildUsageSummaryAsync(Guid userId, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var monthStart = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);

        var uploadBytes = await dbContext.Uploads
            .Where(u => u.Project.UserId == userId)
            .Select(u => (long?)u.FileSize)
            .SumAsync(cancellationToken) ?? 0L;

        var exportBytes = await dbContext.ExportedFiles
            .Where(e => e.Project.UserId == userId)
            .Select(e => (long?)e.FileSizeBytes)
            .SumAsync(cancellationToken) ?? 0L;

        var jobsThisMonth = await dbContext.ReconstructionJobs
            .CountAsync(j => j.Page.Project.UserId == userId && j.CreatedAt >= monthStart, cancellationToken);

        var exportsThisMonth = await dbContext.ExportedFiles
            .CountAsync(e => e.Project.UserId == userId && e.CreatedAt >= monthStart, cancellationToken);

        var meteredAiOps = await dbContext.UsageMeterEvents
            .Where(e => e.UserId == userId && e.MetricType == "ai_operations" && e.RecordedAt >= monthStart)
            .Select(e => (long?)e.Quantity)
            .SumAsync(cancellationToken) ?? 0L;

        var meteredApiReqs = await dbContext.UsageMeterEvents
            .Where(e => e.UserId == userId && e.MetricType == "api_requests" && e.RecordedAt >= monthStart)
            .Select(e => (long?)e.Quantity)
            .SumAsync(cancellationToken) ?? 0L;

        var activeKeys = await dbContext.ExternalApiKeys
            .CountAsync(k => k.UserId == userId && k.RevokedAt == null, cancellationToken);

        var teamMembers = await dbContext.TeamMembers
            .Where(m => m.Workspace.OwnerUserId == userId)
            .Select(m => m.UserId)
            .Distinct()
            .CountAsync(cancellationToken);

        return new UsageSummaryDto(
            uploadBytes + exportBytes,
            jobsThisMonth,
            (int)Math.Min(int.MaxValue, meteredAiOps + jobsThisMonth),
            exportsThisMonth,
            (int)Math.Min(int.MaxValue, meteredApiReqs),
            activeKeys,
            teamMembers);
    }

    private static PlanCatalogItemDto ResolvePlan(string planCode) =>
        Plans.TryGetValue(planCode, out var p) ? p : Plans["free"];

    private static UserSubscriptionDto MapSubscriptionDto(UserSubscription s)
    {
        var plan = ResolvePlan(s.PlanCode);
        return new UserSubscriptionDto(
            s.Id,
            s.UserId,
            plan.PlanCode,
            plan.Name,
            s.Status,
            s.Provider,
            s.ProviderCustomerId,
            s.ProviderSubscriptionId,
            s.MonthlyPriceCents,
            s.CurrentPeriodStart,
            s.CurrentPeriodEnd,
            s.CancelAtPeriodEnd,
            plan.Entitlements);
    }

    private static BillingInvoiceDto MapInvoiceDto(BillingInvoice i) => new(
        i.Id,
        i.PlanCode,
        i.AmountCents,
        i.Currency,
        i.Status,
        i.ProviderCheckoutId,
        i.ProviderInvoiceId,
        i.ReconciledByWebhookEventId,
        i.ReconciledAt,
        i.IssuedAt,
        i.PaidAt);

    public static bool VerifyWebhookSignature(string rawBody, string? signatureHeader, string secret, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(signatureHeader) || string.IsNullOrWhiteSpace(secret))
        {
            return false;
        }

        string? timestampStr = null;
        string? sigHex = null;
        foreach (var part in signatureHeader.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var idx = part.IndexOf('=');
            if (idx <= 0) continue;
            var key = part[..idx].Trim();
            var val = part[(idx + 1)..].Trim();
            if (key == "t") timestampStr = val;
            else if (key == "v1") sigHex = val;
        }

        if (!long.TryParse(timestampStr, out var unixTs) || string.IsNullOrWhiteSpace(sigHex))
        {
            return false;
        }

        if (Math.Abs(now.ToUnixTimeSeconds() - unixTs) > 300)
        {
            return false;
        }

        var signedPayload = $"{unixTs}.{rawBody}";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var computedBytes = hmac.ComputeHash(Encoding.UTF8.GetBytes(signedPayload));
        var computedHex = Convert.ToHexStringLower(computedBytes);

        byte[] expectedBytes;
        byte[] providedBytes;
        try
        {
            expectedBytes = Encoding.ASCII.GetBytes(computedHex);
            providedBytes = Encoding.ASCII.GetBytes(sigHex.ToLowerInvariant());
        }
        catch
        {
            return false;
        }

        return expectedBytes.Length == providedBytes.Length
            && CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
    }
}
