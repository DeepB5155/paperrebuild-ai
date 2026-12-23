using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Entities;
using PaperRebuild.Domain.Exceptions;
using PaperRebuild.Infrastructure.Auth;
using PaperRebuild.Infrastructure.Persistence;
using PaperRebuild.Infrastructure.Reconstruction;

namespace PaperRebuild.Infrastructure.Commercial;

public sealed class ExternalApiKeyService(
    PaperRebuildDbContext dbContext,
    IBillingService billingService,
    IJwtTokenService tokenService,
    ICorrelationIdAccessor correlationIdAccessor,
    TimeProvider timeProvider) : IExternalApiKeyService
{
    private static readonly JsonSerializerOptions CamelJson = ReconstructionVersionMapper.CamelJson;

    public async Task<IReadOnlyList<ExternalApiKeyDto>> ListKeysAsync(Guid userId, CancellationToken cancellationToken)
    {
        var keys = await dbContext.ExternalApiKeys
            .AsNoTracking()
            .Where(k => k.UserId == userId)
            .OrderByDescending(k => k.CreatedAt)
            .ToListAsync(cancellationToken);

        return keys.Select(MapDto).ToList();
    }

    public async Task<CreateApiKeyResponse> CreateKeyAsync(
        Guid userId,
        CreateApiKeyRequest request,
        CancellationToken cancellationToken)
    {
        var cleanName = (request.Name ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(cleanName))
        {
            throw new DomainValidationException("API key name is required.");
        }

        var dashboard = await billingService.GetBillingDashboardAsync(userId, cancellationToken);
        var activeCount = await dbContext.ExternalApiKeys
            .CountAsync(k => k.UserId == userId && k.RevokedAt == null, cancellationToken);

        if (activeCount >= dashboard.Subscription.Entitlements.MaxApiKeys)
        {
            throw new ForbiddenException(
                $"API key quota exceeded for plan '{dashboard.Subscription.PlanName}' (max {dashboard.Subscription.Entitlements.MaxApiKeys}).");
        }

        var scopes = (request.Scopes is { Count: > 0 }
            ? request.Scopes
            : ["projects:read", "intelligence:search", "exports:read"])
            .Select(s => s.Trim())
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var rawSecret = $"prb_live_{tokenService.CreateOpaqueToken()[..32]}";
        var keyHash = tokenService.HashToken(rawSecret);
        var prefix = rawSecret[..14];
        var now = timeProvider.GetUtcNow();

        var entity = new ExternalApiKey
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Name = cleanName,
            KeyPrefix = prefix,
            KeyHash = keyHash,
            ScopesJson = JsonSerializer.Serialize(scopes, CamelJson),
            RateLimitPerMinute = Math.Clamp(request.RateLimitPerMinute, 5, 1000),
            WindowResetAt = now.AddMinutes(1),
            ExpiresAt = request.ExpiresInDays.HasValue ? now.AddDays(Math.Clamp(request.ExpiresInDays.Value, 1, 365)) : null,
            CreatedAt = now
        };
        dbContext.ExternalApiKeys.Add(entity);

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Action = "apikey.created",
            EntityType = "external_api_key",
            EntityId = entity.Id,
            MetadataJson = JsonSerializer.Serialize(new { cleanName, prefix, scopes, entity.RateLimitPerMinute }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        return new CreateApiKeyResponse(MapDto(entity), rawSecret);
    }

    public async Task RevokeKeyAsync(Guid userId, Guid keyId, CancellationToken cancellationToken)
    {
        var key = await dbContext.ExternalApiKeys
            .SingleOrDefaultAsync(k => k.Id == keyId && k.UserId == userId, cancellationToken)
            ?? throw new NotFoundException("ExternalApiKey", keyId);

        if (key.RevokedAt is null)
        {
            var now = timeProvider.GetUtcNow();
            key.RevokedAt = now;
            dbContext.AuditEvents.Add(new AuditEvent
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Action = "apikey.revoked",
                EntityType = "external_api_key",
                EntityId = key.Id,
                MetadataJson = JsonSerializer.Serialize(new { key.KeyPrefix }, CamelJson),
                CorrelationId = correlationIdAccessor.CorrelationId,
                CreatedAt = now
            });
            await dbContext.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task<(bool Authenticated, bool RateLimited, Guid UserId, string UserEmail, string PlatformRole, IReadOnlyList<string> Scopes)> ValidateAndConsumeKeyAsync(
        string rawKey,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(rawKey))
        {
            return (false, false, Guid.Empty, string.Empty, "User", Array.Empty<string>());
        }

        var keyHash = tokenService.HashToken(rawKey.Trim());
        var now = timeProvider.GetUtcNow();

        var entity = await dbContext.ExternalApiKeys
            .Include(k => k.User)
            .SingleOrDefaultAsync(k => k.KeyHash == keyHash, cancellationToken);

        if (entity is null ||
            entity.RevokedAt is not null ||
            (entity.ExpiresAt is not null && entity.ExpiresAt <= now) ||
            !entity.User.IsActive)
        {
            return (false, false, Guid.Empty, string.Empty, "User", Array.Empty<string>());
        }

        if (now >= entity.WindowResetAt)
        {
            entity.WindowResetAt = now.AddMinutes(1);
            entity.RequestsWindowCount = 0;
        }

        if (entity.RequestsWindowCount >= entity.RateLimitPerMinute)
        {
            return (false, true, entity.UserId, entity.User.Email, entity.User.PlatformRole, Array.Empty<string>());
        }

        entity.RequestsWindowCount += 1;
        entity.RequestsUsedTotal += 1;
        entity.LastUsedAt = now;

        dbContext.UsageMeterEvents.Add(new UsageMeterEvent
        {
            Id = Guid.NewGuid(),
            UserId = entity.UserId,
            MetricType = "api_requests",
            Quantity = 1,
            ResourceId = entity.Id.ToString(),
            MetadataJson = "{}",
            RecordedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);

        var scopes = JsonSerializer.Deserialize<List<string>>(entity.ScopesJson, CamelJson) ?? [];
        return (true, false, entity.UserId, entity.User.Email, entity.User.PlatformRole, scopes);
    }

    public ApiDocsSummaryDto GetDeveloperDocs() => new(
        "v1",
        "X-API-Key: prb_live_...",
        "Authorization: Bearer <jwt>",
        "X-Billing-Signature: t=<unix_ts>,v1=<hmac_sha256_hex>",
        ["projects:read", "intelligence:search", "intelligence:qa", "exports:read", "teams:read"],
        [
            new("GET", "/api/v1/projects", "Bearer or X-API-Key", "projects:read", "List owned and team-shared reconstruction projects."),
            new("GET", "/api/v1/projects/{projectId}/intelligence/search?q=...", "Bearer or X-API-Key", "intelligence:search", "Full-text search across page OCR and user-corrected text regions."),
            new("POST", "/api/v1/projects/{projectId}/intelligence/qa", "Bearer or X-API-Key", "intelligence:qa", "Run grounded Q&A returning page/fragment/coordinate citations."),
            new("POST", "/api/v1/projects/{projectId}/intelligence/searchable-pdf", "Bearer or X-API-Key", "exports:read", "Build a searchable PDF preserving original raster images."),
            new("GET", "/api/v1/analytics/usage", "Bearer or X-API-Key", "projects:read", "Fetch metered storage, processing, export, and API usage stats."),
            new("POST", "/api/v1/billing/webhook", "HMAC-SHA256 Signed", "webhook", "Verified payment gateway webhook endpoint with idempotent reconciliation.")
        ]);

    private static ExternalApiKeyDto MapDto(ExternalApiKey k) => new(
        k.Id,
        k.Name,
        k.KeyPrefix,
        JsonSerializer.Deserialize<List<string>>(k.ScopesJson, CamelJson) ?? [],
        k.RateLimitPerMinute,
        k.RequestsUsedTotal,
        k.LastUsedAt,
        k.ExpiresAt,
        k.RevokedAt,
        k.CreatedAt);
}
