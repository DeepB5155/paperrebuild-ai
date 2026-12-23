using System.Collections.Concurrent;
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
using PaperRebuild.Infrastructure.Reconstruction;

namespace PaperRebuild.Tests;

public sealed class RestorationContentIntegrationTests : IAsyncLifetime
{
    private const string TestSigningKey = "integration-test-jwt-signing-key-with-at-least-64-characters-12345";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly PostgresTestDatabase _testDb = new();
    private WebApplicationFactory<Program> _factory = null!;
    private readonly InMemoryObjectStorage _storage = new();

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
                services.RemoveAll<IObjectStorageService>();
                services.AddSingleton<IObjectStorageService>(_storage);
                services.RemoveAll<IFeatureExtractionService>();
                services.AddScoped<IFeatureExtractionService, StubFeatureService>();
                services.RemoveAll<IAiRestorationContentClient>();
                services.AddSingleton(new StubAiRestorationClient(_storage));
                services.AddScoped<IAiRestorationContentClient>(sp => sp.GetRequiredService<StubAiRestorationClient>());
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
    public async Task ContentIntelligence_OptInRestorationConsent_MaskDownload_OcrEvaluation_And_Ownership()
    {
        using var clientA = _factory.CreateClient();
        using var clientB = _factory.CreateClient();

        await RegisterAndAuthAsync(clientA, "p17-a@example.local");
        await RegisterAndAuthAsync(clientB, "p17-b@example.local");

        var projResp = await clientA.PostAsJsonAsync("/api/v1/projects", new CreateProjectRequest(
            Name: "Phase 17 Restoration Proj",
            InputMode: InputMode.Combined,
            OutputMode: OutputMode.Both,
            PageMode: PageMode.Single,
            CutType: CutType.Irregular));
        projResp.EnsureSuccessStatusCode();
        var project = (await projResp.Content.ReadFromJsonAsync<ProjectDetailDto>(JsonOptions))!;
        var pages = (await clientA.GetFromJsonAsync<List<DocumentPageDto>>($"/api/v1/projects/{project.Id}/pages", JsonOptions))!;
        var pageId = pages[0].Id;

        Guid versionId;
        const string origKey = "projects/p17/orig.png";
        var originalFakeBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4 };
        await _storage.PutObjectAsync(origKey, new MemoryStream(originalFakeBytes), "image/png", CancellationToken.None);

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
                Sha256Hash = "hash-p17",
                CreatedAt = now
            });

            var fragId = Guid.NewGuid();
            db.Fragments.Add(new Fragment
            {
                Id = fragId,
                PageId = pageId,
                UploadId = upId,
                FragmentCode = "F001",
                ImageStorageKey = "test/f1.png",
                Width = 220,
                Height = 160,
                EdgeType = EdgeType.Irregular,
                CreatedAt = now,
                UpdatedAt = now
            });

            var solveJobId = Guid.NewGuid();
            db.ReconstructionJobs.Add(new ReconstructionJob
            {
                Id = solveJobId,
                PageId = pageId,
                JobType = "reconstruction",
                Status = JobStatus.Completed,
                ProgressPercent = 100,
                CurrentStage = "completed",
                AlgorithmVersion = "1.0.0",
                ConfigJson = "{}",
                CreatedAt = now,
                CompletedAt = now
            });

            versionId = Guid.NewGuid();
            var storedMeta = new
            {
                algorithmVersion = "1.0.0",
                sourceMatchJobId = (Guid?)null,
                canvasBounds = new CanvasBoundsDto(0, 0, 220, 160, 220, 160, false, null, null, false),
                diagnostics = new SolverDiagnosticsDto(1, 0, 0, 0, 1, 0, 1, 0, 0, 0, 1.0, 0.0, false, []),
                placementMeta = new Dictionary<string, object>(),
                unplacedFragments = Array.Empty<UnplacedFragmentDto>(),
                components = new[] { new ConnectedComponentDto("C01", [fragId.ToString()], ["F001"], 1.0, [0, 0, 220, 160]) },
                contradictions = Array.Empty<ContradictionDto>(),
                alternatives = Array.Empty<AlternativeLayoutSummaryDto>(),
                processingMs = 5.0
            };

            db.ReconstructionVersions.Add(new ReconstructionVersion
            {
                Id = versionId,
                JobId = solveJobId,
                VersionNumber = 1,
                OriginalOutputStorageKey = origKey,
                MetadataJson = JsonSerializer.Serialize(storedMeta, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }),
                CreatedAt = now
            });

            await db.SaveChangesAsync();
        }

        // 1. Advisory Content Intelligence
        var ciResp = await clientA.PostAsJsonAsync(
            $"/api/v1/projects/{project.Id}/pages/{pageId}/content-intelligence",
            new AnalyzePageContentRequest(ScanDegradedRegions: true));
        Assert.Equal(HttpStatusCode.OK, ciResp.StatusCode);
        var ci = (await ciResp.Content.ReadFromJsonAsync<ContentIntelligenceDto>(JsonOptions))!;
        Assert.True(ci.DocumentTypeSuggestion.IsAdvisoryOnly);
        Assert.False(ci.DocumentTypeSuggestion.HardDependency);
        Assert.True(ci.TableStructure.HasTableStructure);
        Assert.True(ci.ReviewRecommended);
        Assert.Single(ci.DegradedRegions);

        // 2. OCR language evaluation endpoint
        var ocrResp = await clientA.GetAsync("/api/v1/system/ocr-language-evaluation");
        Assert.Equal(HttpStatusCode.OK, ocrResp.StatusCode);
        var ocrEval = (await ocrResp.Content.ReadFromJsonAsync<OcrLanguageEvaluationReportDto>(JsonOptions))!;
        Assert.Contains(ocrEval.EvaluatedScripts, s => s.ScriptId == "latin");

        // 3. Opt-in restoration MUST be rejected without explicit consent
        var noConsentResp = await clientA.PostAsJsonAsync(
            $"/api/v1/reconstructions/{versionId}/restore-derivative",
            new ApplyRestorationRequest(new RestorationSettingsDto(EnableRestoration: true, ExplicitUserConsent: false)));
        Assert.Equal(HttpStatusCode.BadRequest, noConsentResp.StatusCode);

        // 4. Opt-in restoration WITH explicit consent creates separate derivative + mask while preserving original
        var okRestResp = await clientA.PostAsJsonAsync(
            $"/api/v1/reconstructions/{versionId}/restore-derivative",
            new ApplyRestorationRequest(new RestorationSettingsDto(EnableRestoration: true, ExplicitUserConsent: true)));
        Assert.Equal(HttpStatusCode.OK, okRestResp.StatusCode);
        var restored = (await okRestResp.Content.ReadFromJsonAsync<RestoredVersionResponse>(JsonOptions))!;
        Assert.Equal(versionId, restored.SourceVersionId);
        Assert.NotEqual(versionId, restored.RestoredVersion.VersionId);
        Assert.True(restored.Restoration.PreservedOriginalUnmodified);
        Assert.True(restored.Restoration.ExplicitConsentRecorded);
        Assert.NotNull(restored.RestoredVersion.Restoration);

        var derivId = restored.RestoredVersion.VersionId;
        var imgResp = await clientA.GetAsync($"/api/v1/reconstructions/{derivId}/restoration-image");
        var maskResp = await clientA.GetAsync($"/api/v1/reconstructions/{derivId}/restoration-mask");
        Assert.Equal(HttpStatusCode.OK, imgResp.StatusCode);
        Assert.Equal(HttpStatusCode.OK, maskResp.StatusCode);

        // Original image bytes remain unmodified
        var origStream = await _storage.GetObjectAsync(origKey, CancellationToken.None);
        using var ms = new MemoryStream();
        await origStream.CopyToAsync(ms);
        Assert.Equal(originalFakeBytes, ms.ToArray());

        // 5. Cross-user ownership enforcement
        Assert.Equal(HttpStatusCode.Forbidden,
            (await clientB.PostAsJsonAsync($"/api/v1/projects/{project.Id}/pages/{pageId}/content-intelligence", new AnalyzePageContentRequest())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await clientB.GetAsync($"/api/v1/reconstructions/{derivId}/restoration-mask")).StatusCode);
    }

    private static async Task RegisterAndAuthAsync(HttpClient client, string email)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(email, "Password!1234", "Phase17 User"));
        resp.EnsureSuccessStatusCode();
        var auth = (await resp.Content.ReadFromJsonAsync<AuthResponse>(JsonOptions))!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
    }

    private sealed class InMemoryObjectStorage : IObjectStorageService
    {
        private readonly ConcurrentDictionary<string, byte[]> _store = new();

        public async Task PutObjectAsync(string objectKey, Stream content, string contentType, CancellationToken cancellationToken)
        {
            using var ms = new MemoryStream();
            await content.CopyToAsync(ms, cancellationToken);
            _store[objectKey] = ms.ToArray();
        }

        public Task<Stream> GetObjectAsync(string objectKey, CancellationToken cancellationToken)
        {
            if (!_store.TryGetValue(objectKey, out var bytes))
            {
                throw new FileNotFoundException(objectKey);
            }
            return Task.FromResult<Stream>(new MemoryStream(bytes, writable: false));
        }

        public Task<string> GetPresignedReadUrlAsync(string objectKey, TimeSpan expiresIn, CancellationToken cancellationToken) =>
            Task.FromResult($"http://localhost/fake/{objectKey}");

        public Task<bool> ObjectExistsAsync(string objectKey, CancellationToken cancellationToken) =>
            Task.FromResult(_store.ContainsKey(objectKey));

        public Task DeleteObjectAsync(string objectKey, CancellationToken cancellationToken)
        {
            _store.TryRemove(objectKey, out _);
            return Task.CompletedTask;
        }

        public Task<int> CleanupAbandonedMultipartUploadsAsync(TimeSpan maxAge, CancellationToken cancellationToken) =>
            Task.FromResult(0);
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
                "LEDGER",
                new GeometryFeaturesDto(35200, 760, 220, 160, 1.375, [110, 80], [0, 0, 220, 160], 35200, 1.0, 0, 4, [[0, 0], [220, 0], [220, 160], [0, 160]], 64, 0, 0, 4),
                new EdgeFeaturesDto("irregular", 0.75, 0.25, 4, []),
                new VisualFeaturesDto(Enumerable.Repeat(0.04, 24).ToList(), [220, 128, 128], [5, 2, 2], [[235, 230, 220]], Enumerable.Repeat(0.125, 8).ToList(), Enumerable.Repeat(0.125, 8).ToList(), 5, 2, 10, [0.25, 0.25, 0.25, 0.25], 2, 1, 1, 0.05, 0.08, 0.01, [], ["tabular"]),
                new OcrResultDto(true, "stub", "latin", "LEDGER", 0.9, 1, 0, [], "completed", "ok", null),
                new FeatureQualityIndicatorsDto(0.9, [], 1.0, true, false),
                1.2,
                DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow));

        public Task<IReadOnlyList<FragmentFeatureDetailDto>> ListPageFeaturesAsync(Guid userId, Guid pageId, string? featureVersion, CancellationToken cancellationToken) =>
            throw new NotImplementedException();

        public Task<(Stream Content, string ContentType, string FileName)> OpenDebugOverlayStreamAsync(Guid userId, Guid fragmentId, string? featureVersion, CancellationToken cancellationToken) =>
            throw new NotImplementedException();
    }

    private sealed class StubAiRestorationClient(InMemoryObjectStorage storage) : IAiRestorationContentClient
    {
        public Task<AiAnalyzeContentResult> AnalyzeContentAsync(AiAnalyzeContentCommand command, CancellationToken cancellationToken) =>
            Task.FromResult(new AiAnalyzeContentResult(
                "1.0.0",
                new DocumentTypeSuggestionDto("tabular_ledger", 0.88, true, false, new Dictionary<string, double> { ["tabular_ledger"] = 0.88 }, ["detected_table_grid"]),
                new TableStructureAnalysisDto(true, 2, 2, 1, 1, 0.85, []),
                new DiagramContinuityAnalysisDto(false, 0.05, [0.0], 1, 0.4),
                [new DegradedRegionBoxDto("deg-1", command.Fragments.FirstOrDefault()?.FragmentId, "F001", "stain_discoloration", 10, 12, 40, 30, 0.65, 0.8, true, "Stub stain")],
                true,
                new Dictionary<string, int> { ["latin"] = 1 },
                3.2));

        public async Task<AiApplyRestorationResult> ApplyRestorationAsync(AiApplyRestorationCommand command, CancellationToken cancellationToken)
        {
            var rKey = $"projects/{command.ProjectId}/pages/{command.PageId}/reconstructions/{command.TargetVersionId}/restoration_derivative.png";
            var mKey = $"projects/{command.ProjectId}/pages/{command.PageId}/reconstructions/{command.TargetVersionId}/restoration_mask.png";
            await storage.PutObjectAsync(rKey, new MemoryStream([10, 20, 30, 40]), "image/png", cancellationToken);
            await storage.PutObjectAsync(mKey, new MemoryStream([50, 60, 70, 80]), "image/png", cancellationToken);

            var rep = new RestorationDerivativeReportDto(
                Guid.Parse(command.SourceVersionId),
                "1.0.0",
                "Restored derivative (opt-in)",
                rKey,
                mKey,
                "orig-sha",
                "rest-sha",
                "mask-sha",
                true,
                true,
                [new GeneratedRestorationRegionDto("rest-1", "stain_normalization", 10, 12, 40, 30, 600, 0.8, "STAIN NORMALIZED")],
                600,
                0.017,
                command.Settings,
                4.5);
            return new AiApplyRestorationResult(rKey, mKey, rep);
        }

        public Task<OcrLanguageEvaluationReportDto> GetOcrLanguageEvaluationAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new OcrLanguageEvaluationReportDto(
                "1.0.0",
                "paddleocr_onnx_ppocrv4",
                [
                    new OcrScriptEvaluationRowDto("latin", "Latin / English", "supported_measured", "paddleocr_onnx_ppocrv4", 2, 1.0, 0.94, 0.91, 45.0, "Measured ok")
                ],
                ["Supporting evidence only"],
                45.0));
    }
}
