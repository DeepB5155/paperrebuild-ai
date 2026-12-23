using System.Security.Claims;
using System.Text.Json;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Domain.Common;

namespace PaperRebuild.Api.Middleware;

public sealed class ApiKeyAuthMiddleware(RequestDelegate next)
{
    public const string HeaderName = "X-API-Key";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public async Task InvokeAsync(
        HttpContext context,
        IExternalApiKeyService apiKeyService,
        ICorrelationIdAccessor correlationIdAccessor)
    {
        if (context.User.Identity?.IsAuthenticated != true &&
            context.Request.Headers.TryGetValue(HeaderName, out var values))
        {
            var rawKey = values.FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(rawKey))
            {
                var (authenticated, rateLimited, userId, email, platformRole, scopes) =
                    await apiKeyService.ValidateAndConsumeKeyAsync(rawKey, context.RequestAborted);

                if (rateLimited)
                {
                    await WriteErrorAsync(
                        context,
                        StatusCodes.Status429TooManyRequests,
                        ErrorCodes.RateLimitExceeded,
                        "API key per-minute rate limit exceeded.",
                        correlationIdAccessor.CorrelationId);
                    return;
                }

                if (!authenticated)
                {
                    await WriteErrorAsync(
                        context,
                        StatusCodes.Status401Unauthorized,
                        ErrorCodes.Unauthorized,
                        "Invalid, expired, or revoked API key.",
                        correlationIdAccessor.CorrelationId);
                    return;
                }

                var claims = new List<Claim>
                {
                    new(ClaimTypes.NameIdentifier, userId.ToString()),
                    new(ClaimTypes.Email, email),
                    new(ClaimTypes.Role, platformRole),
                    new("auth_method", "api_key")
                };
                foreach (var scope in scopes)
                {
                    claims.Add(new Claim("scope", scope));
                }

                context.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "ApiKey"));
            }
        }

        await next(context);
    }

    private static async Task WriteErrorAsync(
        HttpContext context,
        int statusCode,
        string errorCode,
        string message,
        string correlationId)
    {
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json";
        var envelope = new ApiErrorEnvelope(errorCode, message, statusCode, correlationId, DateTimeOffset.UtcNow);
        await context.Response.WriteAsync(JsonSerializer.Serialize(envelope, JsonOptions));
    }
}
