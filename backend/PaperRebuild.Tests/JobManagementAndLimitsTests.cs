using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Entities;
using PaperRebuild.Domain.Enums;
using PaperRebuild.Infrastructure.Persistence;

namespace PaperRebuild.Tests;

public sealed class JobManagementAndLimitsTests : IAsyncLifetime
{
    private const string TestSigningKey = "integration-test-jwt-signing-key-with-at-least-64-characters-12345";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly PostgresTestDatabase _testDb = new();
    private WebApplicationFactory<Program> _factory = null!;

    public async Task InitializeAsync()
    {
        await _testDb.InitializeAsync();
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:Default", _testDb.ConnectionString);
            builder.UseSetting("Jwt:Issuer", "PaperRebuild.Api");
            builder.UseSetting("Jwt:Audience", "PaperRebuild.Client");
            builder.UseSetting("Jwt:SigningKey", TestSigningKey);
            builder.UseSetting("RateLimiting:AuthPermitLimit", "100");
            builder.UseSetting("AiService:MaxFragmentsPerJob", "1");
        });
    }

    public async Task DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }
        await _testDb.DisposeAsync();
    }

    [Fact]
    public async Task JobsController_Cancel_Retry_Ownership_And_ResourceLimits()
    {
        using var clientA = _factory.CreateClient();
        using var clientB = _factory.CreateClient();

        await RegisterAndAuthAsync(clientA, "jobs-a@example.local");
        await RegisterAndAuthAsync(clientB, "jobs-b@example.local");

        var projResp = await clientA.PostAsJsonAsync("/api/v1/projects", new CreateProjectRequest(
            Name: "Jobs Cancel & Limits Project",
            InputMode: InputMode.Combined,
            OutputMode: OutputMode.Original,
            PageMode: PageMode.Single,
            CutType: CutType.Straight,
            InitialPageCount: 1));
        projResp.EnsureSuccessStatusCode();
        var project = (await projResp.Content.ReadFromJsonAsync<ProjectDetailDto>(JsonOptions))!;
        var pages = (await clientA.GetFromJsonAsync<List<DocumentPageDto>>($"/api/v1/projects/{project.Id}/pages", JsonOptions))!;
        var pageId = pages[0].Id;

        Guid queuedJobId;
        Guid completedJobId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PaperRebuildDbContext>();
            var now = DateTimeOffset.UtcNow;

            queuedJobId = Guid.NewGuid();
            db.ReconstructionJobs.Add(new ReconstructionJob
            {
                Id = queuedJobId,
                PageId = pageId,
                JobType = "reconstruction",
                Status = JobStatus.Queued,
                ProgressPercent = 10,
                CurrentStage = "queued",
                CreatedAt = now
            });

            completedJobId = Guid.NewGuid();
            db.ReconstructionJobs.Add(new ReconstructionJob
            {
                Id = completedJobId,
                PageId = pageId,
                JobType = "matching",
                Status = JobStatus.Completed,
                ProgressPercent = 100,
                CurrentStage = "done",
                CreatedAt = now.AddMinutes(-1),
                CompletedAt = now
            });

            var dummyUploadId = Guid.NewGuid();
            db.Uploads.Add(new Upload
            {
                Id = dummyUploadId,
                ProjectId = project.Id,
                PageId = pageId,
                UploadType = UploadType.Combined,
                OriginalFilename = "dummy.png",
                StorageKey = "test/dummy.png",
                WorkingStorageKey = "test/dummy-work.png",
                ContentType = "image/png",
                FileSize = 128,
                Sha256Hash = "deadbeef",
                CreatedAt = now
            });

            // Seed 2 active fragments exceeding MaxFragmentsPerJob = 1
            for (var i = 1; i <= 2; i++)
            {
                db.Fragments.Add(new Fragment
                {
                    Id = Guid.NewGuid(),
                    PageId = pageId,
                    UploadId = dummyUploadId,
                    FragmentCode = $"F{i:03d}",
                    ImageStorageKey = $"test/frag-{i}.png",
                    MaskStorageKey = $"test/mask-{i}.png",
                    BoundaryJson = "{\"localPolygon\":[[0,0],[100,0],[100,100],[0,100]]}",
                    EdgeType = EdgeType.Straight,
                    Width = 100,
                    Height = 100,
                    SourceX = 0,
                    SourceY = 0,
                    SourceWidth = 100,
                    SourceHeight = 100,
                    DetectionStatus = FragmentDetectionStatus.Detected,
                    CreatedAt = now,
                    UpdatedAt = now
                });
            }
            await db.SaveChangesAsync();
        }

        // List & Get job
        var listed = await clientA.GetFromJsonAsync<List<ReconstructionJobDto>>($"/api/v1/pages/{pageId}/jobs", JsonOptions);
        Assert.Equal(2, listed!.Count);

        var fetched = await clientA.GetFromJsonAsync<ReconstructionJobDto>($"/api/v1/jobs/{queuedJobId}", JsonOptions);
        Assert.Equal(JobStatus.Queued, fetched!.Status);

        // Cancel queued job
        var cancelResp = await clientA.PostAsync($"/api/v1/jobs/{queuedJobId}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, cancelResp.StatusCode);
        var cancelled = (await cancelResp.Content.ReadFromJsonAsync<ReconstructionJobDto>(JsonOptions))!;
        Assert.Equal(JobStatus.Cancelled, cancelled.Status);
        Assert.Equal("JOB_CANCELLED", cancelled.ErrorCode);

        // Idempotent second cancel succeeds; cancelling Completed job returns 409 Conflict
        Assert.Equal(HttpStatusCode.OK, (await clientA.PostAsync($"/api/v1/jobs/{queuedJobId}/cancel", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await clientA.PostAsync($"/api/v1/jobs/{completedJobId}/cancel", null)).StatusCode);

        // Retry cancelled job requeues cleanly with RetryCount = 1
        var retryResp = await clientA.PostAsync($"/api/v1/jobs/{queuedJobId}/retry", null);
        Assert.Equal(HttpStatusCode.OK, retryResp.StatusCode);
        var retried = (await retryResp.Content.ReadFromJsonAsync<ReconstructionJobDto>(JsonOptions))!;
        Assert.Equal(JobStatus.Queued, retried.Status);
        Assert.Equal(1, retried.RetryCount);

        // Ownership checks (User B gets 403 Forbidden)
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.GetAsync($"/api/v1/pages/{pageId}/jobs")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.GetAsync($"/api/v1/jobs/{queuedJobId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.PostAsync($"/api/v1/jobs/{queuedJobId}/cancel", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.PostAsync($"/api/v1/jobs/{queuedJobId}/retry", null)).StatusCode);

        // Resource limit check: AiService:MaxFragmentsPerJob=1 rejects matching & reconstruction cleanly with 400
        var limitMatchResp = await clientA.PostAsJsonAsync($"/api/v1/pages/{pageId}/match", new RunMatchingRequest());
        Assert.Equal(HttpStatusCode.BadRequest, limitMatchResp.StatusCode);
        var limitSolveResp = await clientA.PostAsJsonAsync($"/api/v1/pages/{pageId}/reconstruct", new RunGlobalSolveRequest());
        Assert.Equal(HttpStatusCode.BadRequest, limitSolveResp.StatusCode);
    }

    private static async Task RegisterAndAuthAsync(HttpClient client, string email)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(email, "StrongPass!1234", "Jobs Test"));
        resp.EnsureSuccessStatusCode();
        var auth = (await resp.Content.ReadFromJsonAsync<AuthResponse>(JsonOptions))!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
    }
}
