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
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace PaperRebuild.Tests;

public sealed class MultiPageIntelligenceIntegrationTests : IAsyncLifetime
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
                services.RemoveAll<IAiMultiPageClient>();
                services.AddScoped<IAiMultiPageClient, StubAiMultiPageClient>();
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
    public async Task MultiPageAnalyze_ManualOverride_Reorder_SinglePagePreservation_And_Ownership()
    {
        using var clientA = _factory.CreateClient();
        using var clientB = _factory.CreateClient();

        await RegisterAndAuthAsync(clientA, "mp-a@example.local");
        await RegisterAndAuthAsync(clientB, "mp-b@example.local");

        // 1. Multi-page project with 2 pages and fragments on both
        var multiProjResp = await clientA.PostAsJsonAsync("/api/v1/projects", new CreateProjectRequest(
            Name: "MultiPage Intelligence Proj",
            InputMode: InputMode.Combined,
            OutputMode: OutputMode.Original,
            PageMode: PageMode.Multiple,
            CutType: CutType.Irregular,
            InitialPageCount: 2));
        multiProjResp.EnsureSuccessStatusCode();
        var project = (await multiProjResp.Content.ReadFromJsonAsync<ProjectDetailDto>(JsonOptions))!;
        var pages = (await clientA.GetFromJsonAsync<List<DocumentPageDto>>($"/api/v1/projects/{project.Id}/pages", JsonOptions))!;
        Assert.Equal(2, pages.Count);
        var p1 = pages[0].Id;
        var p2 = pages[1].Id;

        Guid fragA;
        Guid fragUncertain;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PaperRebuildDbContext>();
            var now = DateTimeOffset.UtcNow;

            var upId = Guid.NewGuid();
            db.Uploads.Add(new Upload
            {
                Id = upId,
                ProjectId = project.Id,
                PageId = p1,
                UploadType = UploadType.Combined,
                OriginalFilename = "sheet.png",
                StorageKey = "test/sheet.png",
                ContentType = "image/png",
                FileSize = 100,
                Sha256Hash = "hash123",
                CreatedAt = now
            });

            fragA = Guid.NewGuid();
            fragUncertain = Guid.NewGuid();
            db.Fragments.AddRange(
                new Fragment
                {
                    Id = fragA,
                    PageId = p1,
                    UploadId = upId,
                    FragmentCode = "F001",
                    ImageStorageKey = "test/f1.png",
                    Width = 200,
                    Height = 150,
                    EdgeType = EdgeType.Irregular,
                    CreatedAt = now,
                    UpdatedAt = now
                },
                new Fragment
                {
                    Id = Guid.NewGuid(),
                    PageId = p2,
                    UploadId = upId,
                    FragmentCode = "F001",
                    ImageStorageKey = "test/f2.png",
                    Width = 200,
                    Height = 150,
                    EdgeType = EdgeType.Straight,
                    CreatedAt = now,
                    UpdatedAt = now
                },
                new Fragment
                {
                    Id = fragUncertain,
                    PageId = p1,
                    UploadId = upId,
                    FragmentCode = "F002",
                    ImageStorageKey = "test/f3.png",
                    Width = 60,
                    Height = 50,
                    EdgeType = EdgeType.Unknown,
                    CreatedAt = now,
                    UpdatedAt = now
                });
            await db.SaveChangesAsync();
        }

        // Analyze project
        var analyzeResp = await clientA.PostAsJsonAsync(
            $"/api/v1/projects/{project.Id}/multipage/analyze",
            new AnalyzeMultiPageRequest(MinAssignmentConfidence: 0.60));
        Assert.Equal(HttpStatusCode.OK, analyzeResp.StatusCode);
        var intel = (await analyzeResp.Content.ReadFromJsonAsync<MultiPageIntelligenceDto>(JsonOptions))!;
        Assert.Equal(3, intel.Diagnostics.TotalFragments);
        Assert.Single(intel.UnassignedFragments);
        Assert.Equal(fragUncertain.ToString(), intel.UnassignedFragments[0].FragmentId);
        Assert.Null(intel.UnassignedFragments[0].SuggestedPageId);

        // Apply manual override: move fragA from p1 -> p2 (collision with existing F001 on p2!), keep fragUncertain unassigned, and swap page order [p2, p1]
        var applyResp = await clientA.PostAsJsonAsync(
            $"/api/v1/projects/{project.Id}/multipage/apply",
            new ApplyMultiPageGroupingRequest(
                Assignments:
                [
                    new FragmentPageOverrideItem(fragA, p2),
                    new FragmentPageOverrideItem(fragUncertain, null),
                ],
                OrderedPageIds: [p2, p1]));
        Assert.Equal(HttpStatusCode.OK, applyResp.StatusCode);
        var applied = (await applyResp.Content.ReadFromJsonAsync<ApplyMultiPageGroupingResponse>(JsonOptions))!;
        Assert.Equal(1, applied.ReassignedCount);
        Assert.Equal(1, applied.UnassignedKeptCount);
        Assert.Equal(p2, applied.UpdatedPages[0].Id);
        Assert.Equal(1, applied.UpdatedPages[0].PageNumber);
        Assert.Equal(p1, applied.UpdatedPages[1].Id);
        Assert.Equal(2, applied.UpdatedPages[1].PageNumber);

        // 2. Single-page project preservation
        var singleProjResp = await clientA.PostAsJsonAsync("/api/v1/projects", new CreateProjectRequest(
            Name: "Single Page Guard",
            InputMode: InputMode.Combined,
            OutputMode: OutputMode.Original,
            PageMode: PageMode.Single,
            CutType: CutType.Straight,
            InitialPageCount: 1));
        var singleProj = (await singleProjResp.Content.ReadFromJsonAsync<ProjectDetailDto>(JsonOptions))!;
        var singleAnalyze = await clientA.PostAsJsonAsync(
            $"/api/v1/projects/{singleProj.Id}/multipage/analyze",
            new AnalyzeMultiPageRequest());
        Assert.Equal(HttpStatusCode.OK, singleAnalyze.StatusCode);
        var singleIntel = (await singleAnalyze.Content.ReadFromJsonAsync<MultiPageIntelligenceDto>(JsonOptions))!;
        Assert.True(singleIntel.Diagnostics.SinglePagePreserved);

        // Attempting to split single-page project across >1 targets returns 400
        var splitBad = await clientA.PostAsJsonAsync(
            $"/api/v1/projects/{singleProj.Id}/multipage/apply",
            new ApplyMultiPageGroupingRequest([
                new FragmentPageOverrideItem(fragA, p1),
                new FragmentPageOverrideItem(fragUncertain, p2)
            ]));
        Assert.Equal(HttpStatusCode.BadRequest, splitBad.StatusCode);

        // 3. Ownership enforcement (User B gets 403)
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.PostAsJsonAsync($"/api/v1/projects/{project.Id}/multipage/analyze", new AnalyzeMultiPageRequest())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.PostAsJsonAsync($"/api/v1/projects/{project.Id}/multipage/apply", new ApplyMultiPageGroupingRequest([]))).StatusCode);
    }

    private sealed class StubFeatureService : IFeatureExtractionService
    {
        public Task<FragmentFeatureDetailDto> ExtractForFragmentAsync(Guid userId, Guid fragmentId, ExtractFeaturesRequest request, CancellationToken ct) =>
            GetFragmentFeaturesAsync(userId, fragmentId, "1.0.0", ct);

        public Task<ExtractPageFeaturesResponse> ExtractForPageAsync(Guid userId, Guid pageId, ExtractFeaturesRequest request, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<FragmentFeatureDetailDto>> ListPageFeaturesAsync(Guid userId, Guid pageId, string? version, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<(Stream Content, string ContentType, string FileName)> OpenDebugOverlayStreamAsync(Guid userId, Guid fragmentId, string? version, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<FragmentFeatureDetailDto> GetFragmentFeaturesAsync(Guid userId, Guid fragmentId, string? version, CancellationToken ct)
        {
            var geom = new GeometryFeaturesDto(30000, 700, 200, 150, 1.33, [100, 75], [0, 0, 200, 150], 30000, 1.0, 0.0, 4, [[0, 0], [200, 0], [200, 150], [0, 150]], 4, 0.0, 0.0, 4);
            var edges = new EdgeFeaturesDto("straight", 1.0, 0.0, 4, []);
            var vis = new VisualFeaturesDto(
                [0.2, 0.2, 0.2], [240, 128, 128], [4, 2, 2], [[240, 240, 240]],
                [0.125], [0.2, 0.2], 0.1, 0.5, 4, [1, 1, 1, 1], 0, 0, 0, 0.0, 0.1, 0.0, [], ["printed"]);
            var ocr = new OcrResultDto(true, "paddle", "latin", "Page 1 text", 0.9, 1, 0.0,
                [new OcrTextBoxDto("Page 1", 0.9, [[10, 10], [80, 10], [80, 30], [10, 30]], [45, 20], 0.0, 0)],
                "completed", "none", null);
            var qi = new FeatureQualityIndicatorsDto(90, [], 1.0, true, false);
            var now = DateTimeOffset.UtcNow;
            return Task.FromResult(new FragmentFeatureDetailDto(
                Guid.NewGuid(), fragmentId, "F001", "1.0.0", "hash", false, "Page 1 text",
                geom, edges, vis, ocr, qi, 5.0, now, now));
        }
    }

    private sealed class StubAiMultiPageClient : IAiMultiPageClient
    {
        public Task<AiMultiPageResultPayload> AnalyzeAsync(AiMultiPageCommand command, CancellationToken ct)
        {
            if (command.Config.SinglePageMode)
            {
                return Task.FromResult(new AiMultiPageResultPayload(
                    "1.0.0", [], [], [], [], [],
                    new MultiPageDiagnosticsDto(command.Fragments.Count, command.Fragments.Count, 0, 1, 0, 0, true, ["single_page_preserved"]),
                    2.0));
            }

            var assigns = command.Fragments.Select((f, idx) => f.FragmentCode == "F002"
                ? new FragmentPageAssignmentDto(f.FragmentId, f.FragmentCode, null, null, null, "unassigned_uncertain", 0.32, "PAGE-01", 0.30,
                    [new MultiPageAssignmentClueDto("paper_color", 0.36, "Low tint confidence")], "Below threshold")
                : new FragmentPageAssignmentDto(f.FragmentId, f.FragmentCode, $"PAGE-0{(idx % 2) + 1}", (idx % 2) + 1, null, "assigned", 0.88, null, null,
                    [new MultiPageAssignmentClueDto("paper_color", 0.36, "Strong Lab match")], null)).ToList();

            var unassign = assigns.Where(a => a.Status == "unassigned_uncertain").ToList();
            var clusters = new List<SuggestedPageClusterDto>
            {
                new("PAGE-01", 1, null, 1, "ACME HEADER", "Page 1", "no_table+no_diagram+text",
                    assigns.Where(a => a.SuggestedPageIndex == 1).Select(a => a.FragmentId).ToList(), 0.88, 0.92, ["Detected page #1"]),
                new("PAGE-02", 2, null, 2, "ACME HEADER", "Page 2", "table+no_diagram+text",
                    assigns.Where(a => a.SuggestedPageIndex == 2).Select(a => a.FragmentId).ToList(), 0.86, 0.90, ["Detected page #2"])
            };
            var patterns = new List<DetectedHeaderFooterPatternDto>
            {
                new("header", "acme header", 2, ["PAGE-01", "PAGE-02"], assigns.Take(2).Select(a => a.FragmentId).ToList(), "mixed")
            };
            var links = new List<FrontBackLinkSuggestionDto>
            {
                new("PAGE-01", "PAGE-02", "PAGE-01", "PAGE-02", 0.78, ["Odd/even parity 1->2"])
            };

            return Task.FromResult(new AiMultiPageResultPayload(
                "1.0.0",
                clusters,
                assigns,
                unassign,
                patterns,
                links,
                new MultiPageDiagnosticsDto(command.Fragments.Count, assigns.Count - unassign.Count, unassign.Count, 2, 1, 1, false, []),
                11.5));
        }
    }

    private static async Task RegisterAndAuthAsync(HttpClient client, string email)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(email, "StrongPass!1234", "MultiPage Test"));
        resp.EnsureSuccessStatusCode();
        var auth = (await resp.Content.ReadFromJsonAsync<AuthResponse>(JsonOptions))!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
    }
}
