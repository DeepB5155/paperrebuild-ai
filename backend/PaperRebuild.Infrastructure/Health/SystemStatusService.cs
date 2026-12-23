using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Infrastructure.Options;
using PaperRebuild.Infrastructure.Persistence;
using StackExchange.Redis;

namespace PaperRebuild.Infrastructure.Health;

public sealed class SystemStatusService(
    PaperRebuildDbContext dbContext,
    IConnectionMultiplexer redis,
    IHttpClientFactory httpClientFactory,
    IOptions<StorageOptions> storageOptions,
    IOptions<AiServiceOptions> aiOptions,
    IHostEnvironment environment,
    ICorrelationIdAccessor correlationIdAccessor,
    ILogger<SystemStatusService> logger) : ISystemStatusService
{
    public async Task<SystemStatusResponse> CheckReadinessAsync(CancellationToken cancellationToken)
    {
        var postgresTask = CheckPostgresAsync(cancellationToken);
        var redisTask = CheckRedisAsync();
        var minioTask = CheckMinioAsync(cancellationToken);
        var aiTask = CheckAiServiceAsync(cancellationToken);

        var dependencies = await Task.WhenAll(postgresTask, redisTask, minioTask, aiTask);
        var allHealthy = dependencies.All(d => d.Status == "healthy");

        return new SystemStatusResponse(
            Service: "PaperRebuild.Api",
            Version: "0.1.0",
            Environment: environment.EnvironmentName,
            Status: allHealthy ? "healthy" : "degraded",
            CorrelationId: correlationIdAccessor.CorrelationId,
            TimestampUtc: DateTimeOffset.UtcNow,
            Dependencies: dependencies);
    }

    private async Task<DependencyHealthDto> CheckPostgresAsync(CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(3));
            var canConnect = await dbContext.Database.CanConnectAsync(timeoutCts.Token);
            sw.Stop();
            return new DependencyHealthDto(
                Name: "postgresql",
                Status: canConnect ? "healthy" : "unhealthy",
                DurationMs: Math.Round(sw.Elapsed.TotalMilliseconds, 2));
        }
        catch (Exception ex)
        {
            sw.Stop();
            logger.LogWarning("PostgreSQL readiness check failed: {ExceptionType}", ex.GetType().Name);
            return new DependencyHealthDto(
                Name: "postgresql",
                Status: "unhealthy",
                DurationMs: Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                Detail: ex.GetType().Name);
        }
    }

    private async Task<DependencyHealthDto> CheckRedisAsync()
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var latency = await redis.GetDatabase().PingAsync();
            sw.Stop();
            return new DependencyHealthDto(
                Name: "redis",
                Status: "healthy",
                DurationMs: Math.Round(latency.TotalMilliseconds, 2));
        }
        catch (Exception ex)
        {
            sw.Stop();
            logger.LogWarning("Redis readiness check failed: {ExceptionType}", ex.GetType().Name);
            return new DependencyHealthDto(
                Name: "redis",
                Status: "unhealthy",
                DurationMs: Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                Detail: ex.GetType().Name);
        }
    }

    private async Task<DependencyHealthDto> CheckMinioAsync(CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var options = storageOptions.Value;
        if (string.IsNullOrWhiteSpace(options.Endpoint))
        {
            sw.Stop();
            return new DependencyHealthDto("minio", "unhealthy", 0, "StorageEndpointNotConfigured");
        }

        try
        {
            var client = httpClientFactory.CreateClient("MinioHealth");
            var healthUri = new Uri($"{options.Endpoint.TrimEnd('/')}/minio/health/live");
            using var response = await client.GetAsync(healthUri, cancellationToken);
            sw.Stop();
            var hasCreds = !string.IsNullOrWhiteSpace(options.AccessKey) &&
                           !string.IsNullOrWhiteSpace(options.SecretKey);
            var detail = hasCreds ? "credentials-configured" : "credentials-missing";
            return new DependencyHealthDto(
                Name: "minio",
                Status: response.IsSuccessStatusCode ? "healthy" : "unhealthy",
                DurationMs: Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                Detail: detail);
        }
        catch (Exception ex)
        {
            sw.Stop();
            logger.LogWarning("MinIO readiness check failed: {ExceptionType}", ex.GetType().Name);
            return new DependencyHealthDto(
                Name: "minio",
                Status: "unhealthy",
                DurationMs: Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                Detail: ex.GetType().Name);
        }
    }

    private async Task<DependencyHealthDto> CheckAiServiceAsync(CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var options = aiOptions.Value;
        if (string.IsNullOrWhiteSpace(options.BaseUrl))
        {
            sw.Stop();
            return new DependencyHealthDto("ai-service", "unhealthy", 0, "AiServiceUrlNotConfigured");
        }

        try
        {
            var client = httpClientFactory.CreateClient("AiService");
            using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
            if (!string.IsNullOrWhiteSpace(correlationIdAccessor.CorrelationId))
            {
                request.Headers.TryAddWithoutValidation("X-Correlation-ID", correlationIdAccessor.CorrelationId);
            }

            using var response = await client.SendAsync(request, cancellationToken);
            sw.Stop();
            return new DependencyHealthDto(
                Name: "ai-service",
                Status: response.IsSuccessStatusCode ? "healthy" : "unhealthy",
                DurationMs: Math.Round(sw.Elapsed.TotalMilliseconds, 2));
        }
        catch (Exception ex)
        {
            sw.Stop();
            logger.LogWarning("AI service readiness check failed: {ExceptionType}", ex.GetType().Name);
            return new DependencyHealthDto(
                Name: "ai-service",
                Status: "unhealthy",
                DurationMs: Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                Detail: ex.GetType().Name);
        }
    }
}
