using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Entities;
using PaperRebuild.Domain.Enums;
using PaperRebuild.Infrastructure.Persistence;

namespace PaperRebuild.Tests;

public sealed class ScaleOperationsIntegrationTests : IAsyncLifetime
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
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IFeatureExtractionService>();
                services.AddScoped<IFeatureExtractionService, StubFeatureService>();
                services.RemoveAll<IAiScaleClient>();
                services.AddScoped<IAiScaleClient, StubScaleClient>();
            });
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
    public async Task LargeScaleSolve_IncrementalReuse_StressReport_And_Ownership()
    {
        using var clientA = _factory.CreateClient();
        using var clientB = _factory.CreateClient();

        await RegisterAndAuthAsync(clientA, "scale-a@example.local");
        await RegisterAndAuthAsync(clientB, "scale-b@example.local");

        var projResp = await clientA.PostAsJsonAsync("/api/v1/projects", new CreateProjectRequest(
            Name: "Phase 18 Large Scale",
            InputMode: InputMode.Combined,
            OutputMode: OutputMode.Original,
            PageMode: PageMode.Single,
            CutType: CutType.Irregular));
        projResp.EnsureSuccessStatusCode();
        var project = (await projResp.Content.ReadFromJsonAsync<ProjectDetailDto>(JsonOptions))!;
        var pages = (await clientA.GetFromJsonAsync<List<DocumentPageDto>>($"/api/v1/projects/{project.Id}/pages", JsonOptions))!;
        var pageId = pages[0].Id;

        Guid f1, f2;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PaperRebuildDbContext>();
            var now = DateTimeOffset.UtcNow;
            var upId = Guid.NewGuid();
            db.Uploads.Add(new Upload
            {
                Id = upId,
                ProjectId = project.Id,
                PageId = pageId,
                UploadType = UploadType.Combined,
                OriginalFilename = "sheet.png",
                StorageKey = "test/sheet.png",
                ContentType = "image/png",
                FileSize = 100,
                Sha256Hash = "scalehash",
                CreatedAt = now
            });
            f1 = Guid.NewGuid();
            f2 = Guid.NewGuid();
            db.Fragments.AddRange(
                new Fragment
                {
                    Id = f1,
                    PageId = pageId,
                    UploadId = upId,
                    FragmentCode = "F001",
                    ImageStorageKey = "test/f1.png",
                    Width = 110,
                    Height = 95,
                    EdgeType = EdgeType.Irregular,
                    CreatedAt = now,
                    UpdatedAt = now
                },
                new Fragment
                {
                    Id = f2,
                    PageId = pageId,
                    UploadId = upId,
                    FragmentCode = "F002",
                    ImageStorageKey = "test/f2.png",
                    Width = 110,
                    Height = 95,
                    EdgeType = EdgeType.Irregular,
                    CreatedAt = now,
                    UpdatedAt = now
                });
            await db.SaveChangesAsync();
        }

        // 1. Hierarchical large-scale solve
        var solveResp = await clientA.PostAsJsonAsync(
            $"/api/v1/projects/{project.Id}/pages/{pageId}/reconstruct-large-scale",
            new ReconstructLargeScaleRequest(EnableHierarchical: true, EnableIncrementalReuse: false));
        Assert.Equal(HttpStatusCode.OK, solveResp.StatusCode);
        var solved = (await solveResp.Content.ReadFromJsonAsync<LargeScalePageSolveResponse>(JsonOptions))!;
        Assert.Equal(2, solved.FragmentCount);
        Assert.True(solved.HierarchicalReport.HierarchicalStagingUsed);
        Assert.Equal(2, solved.SolvedVersion.Placements.Count);

        // 2. Incremental recomputation referencing BaseVersionId
        var incResp = await clientA.PostAsJsonAsync(
            $"/api/v1/projects/{project.Id}/pages/{pageId}/reconstruct-large-scale",
            new ReconstructLargeScaleRequest(
                EnableHierarchical: true,
                EnableIncrementalReuse: true,
                BaseVersionId: solved.SolvedVersion.VersionId,
                ChangedFragmentIds: [f2]));
        Assert.Equal(HttpStatusCode.OK, incResp.StatusCode);
        var incSolved = (await incResp.Content.ReadFromJsonAsync<LargeScalePageSolveResponse>(JsonOptions))!;
        Assert.True(incSolved.HierarchicalReport.IncrementalReuseUsed);
        Assert.Equal(1, incSolved.HierarchicalReport.ReusedFragmentCount);

        // 3. System stress benchmark endpoint
        var benchResp = await clientA.GetAsync("/api/v1/system/scale-benchmark?scales=200,500,1000");
        Assert.Equal(HttpStatusCode.OK, benchResp.StatusCode);
        var bench = (await benchResp.Content.ReadFromJsonAsync<Phase18StressReportDto>(JsonOptions))!;
        Assert.Equal([200, 500, 1000], bench.ScalesTested);
        Assert.True(bench.CheckpointResumabilityVerified);

        // 4. Cross-user ownership enforcement
        Assert.Equal(HttpStatusCode.Forbidden,
            (await clientB.PostAsJsonAsync(
                $"/api/v1/projects/{project.Id}/pages/{pageId}/reconstruct-large-scale",
                new ReconstructLargeScaleRequest())).StatusCode);
    }

    private static async Task RegisterAndAuthAsync(HttpClient client, string email)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(email, "Password!1234", "Phase18 User"));
        resp.EnsureSuccessStatusCode();
        var auth = (await resp.Content.ReadFromJsonAsync<AuthResponse>(JsonOptions))!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
    }

    private sealed class StubFeatureService : IFeatureExtractionService
    {
        public Task<FragmentFeatureDetailDto> ExtractForFragmentAsync(Guid userId, Guid fragmentId, ExtractFeaturesRequest request, CancellationToken cancellationToken) =>
            GetFragmentFeaturesAsync(userId, fragmentId, null, cancellationToken);

        public Task<ExtractPageFeaturesResponse> ExtractForPageAsync(Guid userId, Guid pageId, ExtractFeaturesRequest request, CancellationToken cancellationToken) =>
            throw new NotImplementedException();

        public Task<FragmentFeatureDetailDto> GetFragmentFeaturesAsync(Guid userId, Guid fragmentId, string? featureVersion, CancellationToken cancellationToken) =>
            Task.FromResult(new FragmentFeatureDetailDto(
                Guid.NewGuid(),
                fragmentId,
                "F001",
                "1.0.0",
                "hash",
                false,
                null,
                new GeometryFeaturesDto(10450, 410, 110, 95, 1.15, [55, 47.5], [0, 0, 110, 95], 10450, 1.0, 0, 4, [[0, 0], [110, 0], [110, 95], [0, 95]], 32, 0, 0, 4),
                new EdgeFeaturesDto("irregular", 0.75, 0.25, 4, []),
                new VisualFeaturesDto(Enumerable.Repeat(0.04, 24).ToList(), [230, 128, 128], [4, 1, 1], [[235, 230, 220]], Enumerable.Repeat(0.125, 8).ToList(), Enumerable.Repeat(0.125, 8).ToList(), 5, 2, 10, [0.25, 0.25, 0.25, 0.25], 0, 0, 0, 0.0, 0.05, 0.0, [], []),
                new OcrResultDto(false, "disabled", "latin", "", 0, 0, 0, [], "disabled", "ok", null),
                new FeatureQualityIndicatorsDto(0.9, [], 1.0, true, false),
                1.0,
                DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow));

        public Task<IReadOnlyList<FragmentFeatureDetailDto>> ListPageFeaturesAsync(Guid userId, Guid pageId, string? featureVersion, CancellationToken cancellationToken) =>
            throw new NotImplementedException();

        public Task<(Stream Content, string ContentType, string FileName)> OpenDebugOverlayStreamAsync(Guid userId, Guid fragmentId, string? featureVersion, CancellationToken cancellationToken) =>
            throw new NotImplementedException();
    }

    private sealed class StubScaleClient : IAiScaleClient
    {
        public Task<AiScaleSolveResult> MatchAndSolveAsync(AiScaleSolveCommand command, CancellationToken cancellationToken)
        {
            var n = command.Nodes.Count;
            var placements = command.Nodes.Select((node, idx) => new AiPlacedFragmentPoseResult(
                node.FragmentId,
                node.FragmentCode,
                idx * 110.0,
                0.0,
                0.0,
                1.0,
                0.92,
                false,
                true,
                "automatic",
                "C01",
                false,
                [])).ToList();

            var incUsed = command.IncrementalDelta is not null && command.IncrementalDelta.PriorPlacements.Count > 0;
            var reused = incUsed ? Math.Max(1, n - command.IncrementalDelta!.ChangedFragmentIds.Count) : 0;

            return Task.FromResult(new AiScaleSolveResult(
                "1.0.0",
                n,
                n * (n - 1) / 2,
                Math.Max(0, n * (n - 1) / 2 - 1),
                Math.Max(1, n - 1),
                2.5,
                new AiGlobalSolveResult(
                    "1.0.0",
                    placements,
                    [],
                    [new ConnectedComponentDto("C01", placements.Select(p => p.FragmentId).ToList(), placements.Select(p => p.FragmentCode).ToList(), 0.92, [0, 0, n * 110.0, 95])],
                    [],
                    [],
                    new CanvasBoundsDto(0, 0, n * 110.0, 95, n * 110.0, 95, false, null, null, false),
                    new SolverDiagnosticsDto(n, Math.Max(0, n - 1), 0, 0, n, 0, 1, 0, 0, 0, 0.92, 0.1, false, []),
                    1.8),
                new HierarchicalStageReportDto(true, 1, 0, incUsed, reused, n - reused, 154.0, 1.8),
                1.4));
        }

        public Task<Phase18StressReportDto> GetStressReportAsync(string scalesCsv, CancellationToken cancellationToken) =>
            Task.FromResult(new Phase18StressReportDto(
                "1.0.0",
                [200, 500, 1000],
                [
                    new ScaleBenchmarkRowDto(200, 45, 22, 68, 4.2, 1800, 18100, 380, 1.0, 1.0, 0.1, 2940),
                    new ScaleBenchmarkRowDto(500, 120, 65, 190, 9.8, 5200, 119550, 980, 1.0, 1.0, 0.15, 2630),
                    new ScaleBenchmarkRowDto(1000, 310, 160, 480, 19.4, 12400, 487100, 1960, 0.99, 0.99, 0.25, 2080)
                ],
                new GpuAccelerationEvaluationDto(["CPUExecutionProvider"], false, 3.2, false, "CPU BLAS sufficient"),
                true,
                true,
                ["Coarse-to-fine indexing"],
                740));
    }
}
