using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PaperRebuild.Application.Abstractions;

namespace PaperRebuild.Tests;

public sealed class HealthEndpointTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public HealthEndpointTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<ISystemStatusService>();
                services.AddScoped<ISystemStatusService, FakeSystemStatusService>();
            });
        });
    }

    [Fact]
    public async Task LiveEndpoint_ReturnsOk_AndEchoesCorrelationId()
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.Add("X-Correlation-ID", "smoke-corr-001");

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.TryGetValues("X-Correlation-ID", out var values));
        Assert.Equal("smoke-corr-001", values.Single());
    }

    [Fact]
    public async Task SystemStatusEndpoint_ReturnsExpectedDependencies()
    {
        using var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/v1/system/status");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var payload = await response.Content.ReadFromJsonAsync<SystemStatusResponse>();
        Assert.NotNull(payload);
        Assert.Equal("healthy", payload.Status);
        Assert.Equal(4, payload.Dependencies.Count);
    }

    private sealed class FakeSystemStatusService(ICorrelationIdAccessor correlationIdAccessor)
        : ISystemStatusService
    {
        public Task<SystemStatusResponse> CheckReadinessAsync(CancellationToken cancellationToken)
        {
            var result = new SystemStatusResponse(
                Service: "PaperRebuild.Api",
                Version: "0.1.0",
                Environment: "Testing",
                Status: "healthy",
                CorrelationId: correlationIdAccessor.CorrelationId,
                TimestampUtc: DateTimeOffset.UtcNow,
                Dependencies:
                [
                    new DependencyHealthDto("postgresql", "healthy", 1.1),
                    new DependencyHealthDto("redis", "healthy", 0.8),
                    new DependencyHealthDto("minio", "healthy", 1.5, "credentials-configured"),
                    new DependencyHealthDto("ai-service", "healthy", 2.0)
                ]);

            return Task.FromResult(result);
        }
    }
}
