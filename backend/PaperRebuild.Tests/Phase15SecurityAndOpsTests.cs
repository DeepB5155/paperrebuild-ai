using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace PaperRebuild.Tests;

public sealed class Phase15SecurityAndOpsTests : IAsyncLifetime
{
    private const string TestSigningKey = "integration-test-jwt-signing-key-with-at-least-64-characters-12345";
    private readonly PostgresTestDatabase _testDb = new();
    private WebApplicationFactory<Program> _prodFactory = null!;

    public async Task InitializeAsync()
    {
        await _testDb.InitializeAsync();
        _prodFactory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("ConnectionStrings:Default", _testDb.ConnectionString);
            builder.UseSetting("Jwt:Issuer", "PaperRebuild.Api");
            builder.UseSetting("Jwt:Audience", "PaperRebuild.Client");
            builder.UseSetting("Jwt:SigningKey", TestSigningKey);
            builder.UseSetting("Security:EnableHsts", "true");
            builder.UseSetting("RateLimiting:ApiPermitLimit", "5");
            builder.UseSetting("RateLimiting:ApiWindowSeconds", "60");
        });
    }

    public async Task DisposeAsync()
    {
        if (_prodFactory is not null)
        {
            await _prodFactory.DisposeAsync();
        }
        await _testDb.DisposeAsync();
    }

    [Fact]
    public async Task ProductionMode_EnforcesSecurityHeaders_Metrics_RateLimit_And_HidesSwagger()
    {
        using var client = _prodFactory.CreateClient();

        // 1. Live health responds with hardened security headers + HSTS
        var liveResp = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, liveResp.StatusCode);
        Assert.Equal("nosniff", liveResp.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", liveResp.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("no-referrer", liveResp.Headers.GetValues("Referrer-Policy").Single());
        Assert.True(liveResp.Headers.Contains("Content-Security-Policy"));
        Assert.True(liveResp.Headers.Contains("Strict-Transport-Security"));

        // 2. Swagger/OpenAPI disabled outside Development
        var swaggerResp = await client.GetAsync("/swagger/index.html");
        Assert.Equal(HttpStatusCode.NotFound, swaggerResp.StatusCode);

        // 3. Prometheus /metrics endpoint renders valid metrics text
        var metricsResp = await client.GetAsync("/metrics");
        Assert.Equal(HttpStatusCode.OK, metricsResp.StatusCode);
        var metricsBody = await metricsResp.Content.ReadAsStringAsync();
        Assert.Contains("paperrebuild_api_requests_total", metricsBody);
        Assert.Contains("paperrebuild_api_responses_status_total", metricsBody);
        Assert.Contains("paperrebuild_api_process_memory_bytes", metricsBody);

        // 4. Global API rate limit returns consistent 429 envelope once exhausted
        HttpStatusCode lastStatus = HttpStatusCode.OK;
        for (var i = 0; i < 8; i++)
        {
            var r = await client.GetAsync("/api/v1/system/conventions");
            lastStatus = r.StatusCode;
            if (lastStatus == HttpStatusCode.TooManyRequests)
            {
                var body = await r.Content.ReadAsStringAsync();
                Assert.Contains("RATE_LIMIT_EXCEEDED", body);
                break;
            }
        }
        Assert.Equal(HttpStatusCode.TooManyRequests, lastStatus);
    }
}
