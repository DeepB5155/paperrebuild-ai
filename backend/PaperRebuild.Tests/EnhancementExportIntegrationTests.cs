using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Enums;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace PaperRebuild.Tests;

public sealed class EnhancementExportIntegrationTests : IAsyncLifetime
{
    private const string TestSigningKey = "integration-test-jwt-signing-key-with-at-least-64-characters-12345";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly PostgresTestDatabase _testDb = new();
    private string _minioEndpoint = "http://localhost:9000";
    private string _minioUser = string.Empty;
    private string _minioPass = string.Empty;
    private string _testBucket = string.Empty;
    private AmazonS3Client _s3Client = null!;
    private WebApplicationFactory<Program> _factory = null!;

    public async Task InitializeAsync()
    {
        await _testDb.InitializeAsync();
        var env = LoadDotEnv();
        var port = env.GetValueOrDefault("MINIO_API_PORT", "9000");
        _minioEndpoint = $"http://localhost:{port}";
        _minioUser = env["MINIO_ROOT_USER"];
        _minioPass = env["MINIO_ROOT_PASSWORD"];
        _testBucket = $"paperrebuild-export-test-{Guid.NewGuid():N}";

        _s3Client = new AmazonS3Client(
            new BasicAWSCredentials(_minioUser, _minioPass),
            new AmazonS3Config { ServiceURL = _minioEndpoint, ForcePathStyle = true });

        await _s3Client.PutBucketAsync(new PutBucketRequest
        {
            BucketName = _testBucket,
            CannedACL = S3CannedACL.Private
        });

        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:Default", _testDb.ConnectionString);
            builder.UseSetting("Jwt:Issuer", "PaperRebuild.Api");
            builder.UseSetting("Jwt:Audience", "PaperRebuild.Client");
            builder.UseSetting("Jwt:SigningKey", TestSigningKey);
            builder.UseSetting("RateLimiting:AuthPermitLimit", "100");
            builder.UseSetting("Storage:Endpoint", _minioEndpoint);
            builder.UseSetting("Storage:PublicEndpoint", _minioEndpoint);
            builder.UseSetting("Storage:Bucket", _testBucket);
            builder.UseSetting("Storage:AccessKey", _minioUser);
            builder.UseSetting("Storage:SecretKey", _minioPass);
            builder.UseSetting("Storage:UseSsl", "false");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IAiPreprocessingClient>();
                services.AddScoped<IAiPreprocessingClient, StubPreprocessClient>();
                services.RemoveAll<IAiSegmentationClient>();
                services.AddScoped<IAiSegmentationClient, StubSegClient>();
                services.RemoveAll<IAiFeatureClient>();
                services.AddScoped<IAiFeatureClient, StubFeatureClient>();
                services.RemoveAll<IAiMatchingClient>();
                services.AddScoped<IAiMatchingClient, StubMatchClient>();
                services.RemoveAll<IAiReconstructionClient>();
                services.AddScoped<IAiReconstructionClient, StubSolveClient>();
                services.RemoveAll<IAiRenderingClient>();
                services.AddScoped<IAiRenderingClient, StubRenderClient>();
                services.RemoveAll<IAiEnhancementExportClient>();
                services.AddScoped<IAiEnhancementExportClient, StubEnhExportClient>();
            });
        });
    }

    public async Task DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        if (_s3Client is not null)
        {
            try
            {
                var listed = await _s3Client.ListObjectsV2Async(new ListObjectsV2Request { BucketName = _testBucket });
                foreach (var obj in listed.S3Objects ?? [])
                {
                    await _s3Client.DeleteObjectAsync(_testBucket, obj.Key);
                }
                await _s3Client.DeleteBucketAsync(_testBucket);
            }
            catch
            {
                // Ignore cleanup failure.
            }
            _s3Client.Dispose();
        }

        await _testDb.DisposeAsync();
    }

    [Fact]
    public async Task Enhance_OptInAiFill_MultiPagePdfExport_SeparateOriginalAndEnhanced_Retry_And_Ownership()
    {
        using var clientA = _factory.CreateClient();
        using var clientB = _factory.CreateClient();

        await RegisterAndAuthAsync(clientA, "export-a@example.local");
        await RegisterAndAuthAsync(clientB, "export-b@example.local");

        // Multi-page project with 2 pages
        var projectResp = await clientA.PostAsJsonAsync("/api/v1/projects", new CreateProjectRequest(
            Name: "Multi-Page Export Project",
            InputMode: InputMode.Combined,
            OutputMode: OutputMode.Both,
            PageMode: PageMode.Multiple,
            CutType: CutType.Irregular,
            InitialPageCount: 2));
        projectResp.EnsureSuccessStatusCode();
        var project = (await projectResp.Content.ReadFromJsonAsync<ProjectDetailDto>(JsonOptions))!;
        var pages = (await clientA.GetFromJsonAsync<List<DocumentPageDto>>($"/api/v1/projects/{project.Id}/pages", JsonOptions))!;
        Assert.Equal(2, pages.Count);

        var renderedVersions = new List<Guid>();
        foreach (var pg in pages)
        {
            var pngBytes = CreatePngBytes(220, 160, (byte)(90 + pg.PageNumber * 20));
            using var form = new MultipartFormDataContent();
            var content = new ByteArrayContent(pngBytes);
            content.Headers.ContentType = MediaTypeHeaderValue.Parse("image/png");
            form.Add(content, "files", $"page_{pg.PageNumber}.png");
            form.Add(new StringContent("Combined"), "uploadType");
            form.Add(new StringContent(pg.Id.ToString()), "pageId");

            var upResp = await clientA.PostAsync($"/api/v1/projects/{project.Id}/uploads", form);
            Assert.Equal(HttpStatusCode.Created, upResp.StatusCode);

            Assert.Equal(HttpStatusCode.OK, (await clientA.PostAsJsonAsync($"/api/v1/pages/{pg.Id}/detect", new DetectFragmentsRequest())).StatusCode);
            var solveResp = await clientA.PostAsJsonAsync($"/api/v1/pages/{pg.Id}/reconstruct", new RunGlobalSolveRequest());
            var solved = (await solveResp.Content.ReadFromJsonAsync<ReconstructionVersionDetailDto>(JsonOptions))!;
            var renderResp = await clientA.PostAsJsonAsync($"/api/v1/reconstructions/{solved.VersionId}/render-original", new RenderOriginalRequest());
            var rendered = (await renderResp.Content.ReadFromJsonAsync<RenderedVersionResponse>(JsonOptions))!;
            renderedVersions.Add(rendered.RenderedVersion.VersionId);
        }

        // Default enhancement keeps AI fill DISABLED (enableAiFill = false)
        var p1OrigVerId = renderedVersions[0];
        var enhResp = await clientA.PostAsJsonAsync($"/api/v1/reconstructions/{p1OrigVerId}/enhance", new EnhanceVersionRequest());
        Assert.Equal(HttpStatusCode.OK, enhResp.StatusCode);
        var enhanced = (await enhResp.Content.ReadFromJsonAsync<EnhancedVersionResponse>(JsonOptions))!;
        Assert.False(enhanced.Enhancement.AiFillEnabled);
        Assert.Equal("Enhanced derivative", enhanced.Enhancement.OutputLabel);
        Assert.Equal(p1OrigVerId, enhanced.SourceVersionId);

        // Enhanced image returns 200; AI-fill image must be 404 when not opted in; original image remains intact!
        Assert.Equal(HttpStatusCode.OK, (await clientA.GetAsync($"/api/v1/reconstructions/{enhanced.EnhancedVersion.VersionId}/enhanced-image")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientA.GetAsync($"/api/v1/reconstructions/{enhanced.EnhancedVersion.VersionId}/ai-fill-image")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await clientA.GetAsync($"/api/v1/reconstructions/{enhanced.EnhancedVersion.VersionId}/original-image")).StatusCode);

        // Exporting AiFill before opt-in fails validation cleanly
        var aiExportDenied = await clientA.PostAsJsonAsync($"/api/v1/projects/{project.Id}/exports",
            new CreateExportRequest(ExportFormat.Png, ExportOutputType.AiFill, PageVersionIds: [enhanced.EnhancedVersion.VersionId]));
        Assert.Equal(HttpStatusCode.BadRequest, aiExportDenied.StatusCode);

        // Opt-in AI fill produces separate labeled derivative + regions
        var aiEnhResp = await clientA.PostAsJsonAsync(
            $"/api/v1/reconstructions/{p1OrigVerId}/enhance",
            new EnhanceVersionRequest(new EnhancementSettingsDto(EnableAiFill: true)));
        Assert.Equal(HttpStatusCode.OK, aiEnhResp.StatusCode);
        var aiEnhanced = (await aiEnhResp.Content.ReadFromJsonAsync<EnhancedVersionResponse>(JsonOptions))!;
        Assert.True(aiEnhanced.Enhancement.AiFillEnabled);
        Assert.Equal("AI-generated fill derivative", aiEnhanced.Enhancement.AiFillOutputLabel);
        Assert.Equal(HttpStatusCode.OK, (await clientA.GetAsync($"/api/v1/reconstructions/{aiEnhanced.EnhancedVersion.VersionId}/ai-fill-image")).StatusCode);

        // Export 1: Original multi-page PDF ordering (Page 1, Page 2)
        var expOrigPdf = await clientA.PostAsJsonAsync(
            $"/api/v1/projects/{project.Id}/exports",
            new CreateExportRequest(
                ExportFormat.Pdf,
                ExportOutputType.Original,
                PageVersionIds: [renderedVersions[0], renderedVersions[1]],
                PageSize: "a4",
                Dpi: 150,
                IncludeBoundaries: true));
        Assert.Equal(HttpStatusCode.Created, expOrigPdf.StatusCode);
        var pdfDto = (await expOrigPdf.Content.ReadFromJsonAsync<ExportedFileDetailDto>(JsonOptions))!;
        Assert.Equal(2, pdfDto.PageCount);
        Assert.Equal([1, 2], pdfDto.Pages.Select(p => p.PageNumber).ToList());
        Assert.Equal("Original reconstruction", pdfDto.OutputLabel);

        // Export 2: Separate Enhanced JPG
        var expEnhJpg = await clientA.PostAsJsonAsync(
            $"/api/v1/projects/{project.Id}/exports",
            new CreateExportRequest(
                ExportFormat.Jpg,
                ExportOutputType.Enhanced,
                PageVersionIds: [enhanced.EnhancedVersion.VersionId],
                JpgQuality: 90));
        Assert.Equal(HttpStatusCode.Created, expEnhJpg.StatusCode);
        var jpgDto = (await expEnhJpg.Content.ReadFromJsonAsync<ExportedFileDetailDto>(JsonOptions))!;
        Assert.Equal("Enhanced derivative", jpgDto.OutputLabel);

        // Download & Retry + Project export listing
        var dlResp = await clientA.GetAsync($"/api/v1/exports/{pdfDto.Id}/download");
        Assert.Equal(HttpStatusCode.OK, dlResp.StatusCode);
        var retryResp = await clientA.PostAsync($"/api/v1/exports/{pdfDto.Id}/retry", null);
        Assert.Equal(HttpStatusCode.OK, retryResp.StatusCode);

        var exports = await clientA.GetFromJsonAsync<List<ExportedFileDetailDto>>($"/api/v1/projects/{project.Id}/exports", JsonOptions);
        Assert.Equal(2, exports!.Count);

        // Ownership checks (403 Forbidden for User B)
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.PostAsJsonAsync($"/api/v1/reconstructions/{p1OrigVerId}/enhance", new EnhanceVersionRequest())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.GetAsync($"/api/v1/reconstructions/{enhanced.EnhancedVersion.VersionId}/enhanced-image")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.GetAsync($"/api/v1/reconstructions/{aiEnhanced.EnhancedVersion.VersionId}/ai-fill-image")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.PostAsJsonAsync($"/api/v1/projects/{project.Id}/exports", new CreateExportRequest(ExportFormat.Png))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.GetAsync($"/api/v1/projects/{project.Id}/exports")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.GetAsync($"/api/v1/exports/{pdfDto.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.PostAsync($"/api/v1/exports/{pdfDto.Id}/retry", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.GetAsync($"/api/v1/exports/{pdfDto.Id}/download")).StatusCode);
    }

    [Fact]
    public async Task AutoReconstruct_MixedCombinedAndIndividualUploads_ProducesCleanSeamlessImage()
    {
        using var client = _factory.CreateClient();
        await RegisterAndAuthAsync(client, "auto-rebuild@example.local");

        var projectResp = await client.PostAsJsonAsync("/api/v1/projects", new CreateProjectRequest(
            Name: "Auto Rebuild Mixed Project",
            InputMode: InputMode.Mixed,
            OutputMode: OutputMode.Both,
            PageMode: PageMode.Single,
            CutType: CutType.Irregular,
            InitialPageCount: 1));
        projectResp.EnsureSuccessStatusCode();
        var project = (await projectResp.Content.ReadFromJsonAsync<ProjectDetailDto>(JsonOptions))!;
        var pages = (await client.GetFromJsonAsync<List<DocumentPageDto>>($"/api/v1/projects/{project.Id}/pages", JsonOptions))!;
        var pageId = pages[0].Id;

        // Upload 1 Combined sheet + 1 Individual piece image onto the same page
        foreach (var (uType, fname, shade) in new[] { ("Combined", "sheet.png", (byte)140), ("Individual", "piece.png", (byte)170) })
        {
            var pngBytes = CreatePngBytes(220, 160, shade);
            using var form = new MultipartFormDataContent();
            var content = new ByteArrayContent(pngBytes);
            content.Headers.ContentType = MediaTypeHeaderValue.Parse("image/png");
            form.Add(content, "files", fname);
            form.Add(new StringContent(uType), "uploadType");
            form.Add(new StringContent(pageId.ToString()), "pageId");
            var upResp = await client.PostAsync($"/api/v1/projects/{project.Id}/uploads", form);
            Assert.Equal(HttpStatusCode.Created, upResp.StatusCode);
        }

        // Single 1-click Auto-Reconstruct call chains preprocess -> segment -> features -> match -> solve -> seamless render -> clean enhance
        var autoResp = await client.PostAsJsonAsync(
            $"/api/v1/pages/{pageId}/auto-reconstruct",
            new AutoReconstructRequest(SeamlessBlend: true, CleanOutput: true));
        Assert.Equal(HttpStatusCode.OK, autoResp.StatusCode);

        var result = (await autoResp.Content.ReadFromJsonAsync<AutoReconstructResponse>(JsonOptions))!;
        Assert.Equal(2, result.UploadsProcessed);
        Assert.True(result.FragmentsCount >= 2);
        Assert.True(result.PlacedCount >= 2);
        Assert.True(result.SeamlessBlendApplied);
        Assert.True(result.CleanOutputApplied);
        Assert.Equal(6, result.Stages.Count);
        Assert.NotNull(result.FinalVersion.Render?.SeamlessOutputStorageKey);
        Assert.NotNull(result.FinalVersion.Enhancement?.EnhancedOutputStorageKey);

        var seamlessDl = await client.GetAsync($"/api/v1/reconstructions/{result.RenderedVersionId}/seamless-image");
        Assert.Equal(HttpStatusCode.OK, seamlessDl.StatusCode);
        var enhancedDl = await client.GetAsync($"/api/v1/reconstructions/{result.EnhancedVersionId}/enhanced-image");
        Assert.Equal(HttpStatusCode.OK, enhancedDl.StatusCode);
    }

    private sealed class StubPreprocessClient(IObjectStorageService storage) : IAiPreprocessingClient
    {
        public async Task<AiAnalyzeUploadResult> AnalyzeAsync(AiAnalyzeUploadCommand cmd, CancellationToken ct)
        {
            await using var src = await storage.GetObjectAsync(cmd.StorageKey, ct);
            using var ms = new MemoryStream();
            await src.CopyToAsync(ms, ct);
            var bytes = ms.ToArray();
            var workKey = $"{cmd.StorageKey}.working.png";
            await storage.PutObjectAsync(workKey, new MemoryStream(bytes), "image/png", ct);
            var metrics = new QualityMetricsDto(
                220, 160, 220, 160, 3, "RGB", 1,
                80.0, 0.8, 150.0, 0.0, 0.0, 0.9, 40.0, 120.0, 0.85,
                0.0, 1.0, 0.05, 0.9, 0.95, 0.5, 50.0, 0.5, 0.95, false, 85.0, "good");
            var tf = new CoordinateTransformDto(
                220, 160, 1, 220, 160, 220, 160,
                [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
                [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
                ["decode:PNG:RGB"]);
            return new AiAnalyzeUploadResult(cmd.StorageKey, workKey, workKey, workKey, cmd.ExpectedSha256, "1.0.0", "cfg", cmd.ExpectedSha256, metrics, [], [], tf, 5.0);
        }
    }

    private sealed class StubSegClient(IObjectStorageService storage) : IAiSegmentationClient
    {
        public async Task<AiDetectFragmentsResult> DetectAsync(AiDetectFragmentsCommand cmd, CancellationToken ct)
        {
            await using var src = await storage.GetObjectAsync(cmd.WorkingStorageKey, ct);
            using var ms = new MemoryStream();
            await src.CopyToAsync(ms, ct);
            var bytes = ms.ToArray();
            var list = new List<AiStoredFragmentArtifact>();
            for (var i = 1; i <= 2; i++)
            {
                var aid = Guid.NewGuid().ToString("N");
                var imgKey = $"projects/{cmd.ProjectId}/pages/{cmd.PageId}/fragments/{aid}/cutout.png";
                var maskKey = $"projects/{cmd.ProjectId}/pages/{cmd.PageId}/fragments/{aid}/mask.png";
                await storage.PutObjectAsync(imgKey, new MemoryStream(bytes), "image/png", ct);
                await storage.PutObjectAsync(maskKey, new MemoryStream(bytes), "image/png", ct);
                list.Add(new AiStoredFragmentArtifact(aid, imgKey, maskKey, new AiFragmentMetadataPayload(
                    i, new FragmentBoundingBoxDto(0, 0, 100, 100),
                    [[0, 0], [100, 0], [100, 100], [0, 100]], [[0, 0], [100, 0], [100, 100], [0, 100]],
                    [[1, 0, 0], [0, 1, 0], [0, 0, 1]], [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
                    100, 100, 10000, 400, "irregular", 0.0, 90.0, false, false)));
            }
            return new AiDetectFragmentsResult("1.0.0", 220, 160, "dark", $"projects/{cmd.ProjectId}/overlay.png", list, 5.0);
        }

        public Task<AiStoredFragmentArtifact> ExtractPolygonAsync(AiExtractPolygonCommand c, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<AiStoredFragmentArtifact>> SplitAsync(AiSplitFragmentCommand c, CancellationToken ct) => throw new NotSupportedException();
        public Task<AiStoredFragmentArtifact> MergeAsync(AiMergeFragmentsCommand c, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class StubFeatureClient(IObjectStorageService storage) : IAiFeatureClient
    {
        public async Task<AiExtractFeaturesResult> ExtractAsync(AiExtractFeaturesCommand cmd, CancellationToken ct)
        {
            var dbgKey = $"projects/{cmd.ProjectId}/pages/{cmd.PageId}/fragments/{cmd.FragmentId}/dbg.png";
            await storage.PutObjectAsync(dbgKey, new MemoryStream([1, 2, 3]), "image/png", ct);
            var geo = new GeometryFeaturesDto(10000, 400, 100, 100, 1.0, [50, 50], [0, 0, 100, 100], 10000, 0.99, 0, 4, [[0, 0], [100, 0], [100, 100], [0, 100]], 40, 0.01, 0.01, 4);
            var edges = new EdgeFeaturesDto("irregular", 0.5, 0.5, 4, [new BoundaryEdgeSegmentDto(0, [100, 0], [100, 100], 100, 90, 0.05, 0.02, 0.1, "irregular", 0.9, new double[16], [230, 228, 224], 5.0)]);
            var visual = new VisualFeaturesDto(new double[24], [85, 0, 2], [4, 1, 1], [[230, 228, 224]], new double[8], new double[8], 12.0, 1.1, 5, [0.25, 0.25, 0.25, 0.25], 0, 0, 0, 0.05, 0.1, 0.0, [], []);
            var ocr = new OcrResultDto(false, "disabled", "latin", "", 0, 0, 0, [], "disabled", "Disabled", null);
            var quality = new FeatureQualityIndicatorsDto(0.9, [], 0.99, true, false);
            return new AiExtractFeaturesResult(dbgKey, new AiFragmentFeatureReport(cmd.FragmentId.ToString(), cmd.FragmentCode, "1.0.0", "hash", geo, edges, visual, ocr, quality, 5.0));
        }
    }

    private sealed class StubMatchClient : IAiMatchingClient
    {
        public Task<AiRunMatchingResult> RunMatchingAsync(AiRunMatchingCommand command, CancellationToken ct)
        {
            var a = command.Fragments[0];
            var b = command.Fragments[1];
            var cand = new AiCandidateMatchItem(a.FragmentId, b.FragmentId, a.FragmentCode, b.FragmentCode, 1, "irregular", "irregular", 0.9,
                new ScoreBreakdownDto(0.9, 0.9, 0.9, null, 0.9, ["geometry", "edge", "visual", "color"], ["ocr"],
                    new Dictionary<string, double> { ["geometry"] = 0.3 }, "Experimental", 0.9, "high", ["matched"]),
                new PairwiseTransformDto(0, 2, 0.0, [100.0, 0.0], 1.0, [100.0, 50.0], [0.0, 50.0], 100.0, 0.0));
            return Task.FromResult(new AiRunMatchingResult("1.0.0", command.Fragments.Count, 1, 0, [cand], 5.0));
        }
    }

    private sealed class StubSolveClient : IAiReconstructionClient
    {
        public Task<AiGlobalSolveResult> SolveLayoutAsync(AiSolveLayoutCommand cmd, CancellationToken ct)
        {
            var placements = cmd.Fragments.Select((f, i) => new AiPlacedFragmentPoseResult(
                f.FragmentId, f.FragmentCode, 20.0 + i * 110.0, 20.0, 0.0, 1.0, 0.9, false, false, "automatic", "C01", false, [])).ToList();
            var bounds = new CanvasBoundsDto(0, 0, 260, 150, 260, 150, false, null, null, false);
            var alt = new AiAlternativeLayoutResult(0, placements.Count, 0, 0.9, 0, "Primary", placements, [], bounds);
            var diag = new SolverDiagnosticsDto(placements.Count, 1, 0, 0, placements.Count, 0, 1, 0, 0, 0, 0.9, 0.0, false, []);
            return Task.FromResult(new AiGlobalSolveResult("1.0.0", placements, [], [new ConnectedComponentDto("C01", placements.Select(p => p.FragmentId).ToList(), [], 0.9, [20, 20, 230, 120])], [], [alt], bounds, diag, 2.0));
        }
    }

    private sealed class StubRenderClient(IObjectStorageService storage) : IAiRenderingClient
    {
        public async Task<AiRenderOriginalResult> RenderOriginalAsync(AiRenderOriginalCommand cmd, CancellationToken ct)
        {
            var png = CreatePngBytes(260, 150, 200);
            var origKey = $"projects/{cmd.ProjectId}/pages/{cmd.PageId}/reconstructions/{cmd.VersionId}/original_composite.png";
            var prevKey = $"projects/{cmd.ProjectId}/pages/{cmd.PageId}/reconstructions/{cmd.VersionId}/diagnostics_preview.png";
            await storage.PutObjectAsync(origKey, new MemoryStream(png), "image/png", ct);
            await storage.PutObjectAsync(prevKey, new MemoryStream(png), "image/png", ct);

            var prov = cmd.Placements.Select(p => new FragmentProvenanceRecordDto(
                p.FragmentId, p.FragmentCode, p.SourceUploadId, p.SourceUploadChecksum, p.ImageStorageKey, p.MaskStorageKey,
                p.X, p.Y, p.Rotation, p.Scale, [[1, 0, p.X], [0, 1, p.Y]], 10000, 10000, 0, 0, [0, 0, 100, 100])).ToList();
            var val = new RenderValidationReportDto(true, false, [], 0, 0.0, [], [], 0, 1, 0, [], 20000, 19000, 0.4872, []);
            var summary = new PixelProvenanceSummaryDto(20000, 20000, 0, ["up"], ["sha"], cmd.Config.Interpolation);
            string? seamlessKey = null;
            string? seamlessSha = null;
            if (cmd.Config.SeamlessMode)
            {
                seamlessKey = $"projects/{cmd.ProjectId}/pages/{cmd.PageId}/reconstructions/{cmd.VersionId}/seamless_composite.png";
                seamlessSha = new string('d', 64);
                await storage.PutObjectAsync(seamlessKey, new MemoryStream(png), "image/png", ct);
            }
            var report = new AiOriginalPixelRenderReportPayload("1.0.0", "top_left_origin", 1.0, 260, 150, new string('a', 64), new string('b', 64), val, prov, summary, 5.0, seamlessSha);
            return new AiRenderOriginalResult(origKey, prevKey, report, seamlessKey);
        }
    }

    private sealed class StubEnhExportClient(IObjectStorageService storage) : IAiEnhancementExportClient
    {
        public async Task<AiEnhanceVersionResult> EnhanceAsync(AiEnhanceVersionCommand cmd, CancellationToken ct)
        {
            var png = CreatePngBytes(260, 150, 230);
            var enhKey = $"projects/{cmd.ProjectId}/pages/{cmd.PageId}/reconstructions/{cmd.TargetVersionId}/enhanced_derivative.png";
            await storage.PutObjectAsync(enhKey, new MemoryStream(png), "image/png", ct);

            string? aiKey = null;
            string? aiLabel = null;
            string? aiSha = null;
            IReadOnlyList<GeneratedRegionBoxDto> regions = [];
            if (cmd.Settings.EnableAiFill)
            {
                aiKey = $"projects/{cmd.ProjectId}/pages/{cmd.PageId}/reconstructions/{cmd.TargetVersionId}/ai_fill_derivative.png";
                aiLabel = "AI-generated fill derivative";
                aiSha = new string('c', 64);
                regions = [new GeneratedRegionBoxDto(100, 20, 40, 110, 4400)];
                await storage.PutObjectAsync(aiKey, new MemoryStream(png), "image/png", ct);
            }

            var report = new AiEnhancementReportPayload(
                "1.0.0", "Enhanced derivative", cmd.SourceVersionId, new string('a', 64), new string('b', 64),
                cmd.Settings.EnableAiFill, aiLabel, aiSha, regions, regions.Sum(r => r.PixelCount), 0.11, cmd.Settings, 7.0);
            return new AiEnhanceVersionResult(enhKey, aiKey, report);
        }

        public async Task<AiGenerateExportResult> GenerateExportAsync(AiGenerateExportCommand cmd, CancellationToken ct)
        {
            var ext = cmd.Settings.Format;
            var contentType = ext == "pdf" ? "application/pdf" : ext == "jpg" ? "image/jpeg" : "image/png";
            var key = $"projects/{cmd.ProjectId}/exports/{cmd.ExportId}/reconstruction_{cmd.Settings.OutputType}.{ext}";
            var bytes = ext == "pdf" ? "%PDF-1.4\n%%EOF"u8.ToArray() : CreatePngBytes(260, 150, 210);
            await storage.PutObjectAsync(key, new MemoryStream(bytes), contentType, ct);

            var label = cmd.Settings.OutputType switch
            {
                "enhanced" => "Enhanced derivative",
                "ai_fill" => "AI-generated fill derivative",
                _ => "Original reconstruction"
            };
            var provPages = cmd.Pages
                .OrderBy(p => p.PageNumber)
                .Select(p => new ExportPageProvenanceDto(p.PageId, p.PageNumber, p.VersionId, p.VersionNumber, label, new string('d', 64), 260, 150))
                .ToList();

            return new AiGenerateExportResult(
                "1.0.0", ext, cmd.Settings.OutputType, label, key, $"export.{ext}", contentType, bytes.Length,
                new string('e', 64), provPages.Count, provPages, cmd.Settings, 8.0);
        }
    }

    private static async Task RegisterAndAuthAsync(HttpClient client, string email)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(email, "Password123", email));
        resp.EnsureSuccessStatusCode();
        var auth = await resp.Content.ReadFromJsonAsync<AuthResponse>(JsonOptions);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth!.AccessToken);
    }

    private static byte[] CreatePngBytes(int width, int height, byte seed)
    {
        using var img = new Image<Rgba32>(width, height, new Rgba32(seed, 180, 220, 255));
        using var ms = new MemoryStream();
        img.SaveAsPng(ms);
        return ms.ToArray();
    }

    private static Dictionary<string, string> LoadDotEnv()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var envFile = Path.Combine(dir.FullName, ".env");
            if (File.Exists(envFile))
            {
                return File.ReadAllLines(envFile)
                    .Where(l => !string.IsNullOrWhiteSpace(l) && !l.TrimStart().StartsWith('#') && l.Contains('='))
                    .Select(l => l.Split('=', 2))
                    .ToDictionary(p => p[0].Trim(), p => p[1].Trim());
            }
            dir = dir.Parent;
        }
        throw new InvalidOperationException(".env file not found.");
    }
}
