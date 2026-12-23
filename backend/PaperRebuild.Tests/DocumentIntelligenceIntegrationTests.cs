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

public sealed class DocumentIntelligenceIntegrationTests : IAsyncLifetime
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
        _testBucket = $"paperrebuild-intel-test-{Guid.NewGuid():N}";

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
                services.RemoveAll<IAiDocumentIntelligenceClient>();
                services.AddScoped<IAiDocumentIntelligenceClient, StubIntelligenceClient>();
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
    public async Task Phase19_Extract_Correct_Search_Qa_SearchablePdf_And_Ownership_Work()
    {
        using var clientA = _factory.CreateClient();
        using var clientB = _factory.CreateClient();

        await RegisterAndAuthAsync(clientA, "intel-a@example.local");
        await RegisterAndAuthAsync(clientB, "intel-b@example.local");

        var projResp = await clientA.PostAsJsonAsync("/api/v1/projects", new CreateProjectRequest(
            Name: "Invoice Intelligence Ledger",
            InputMode: InputMode.Combined,
            OutputMode: OutputMode.Both,
            PageMode: PageMode.Single,
            CutType: CutType.Straight,
            InitialPageCount: 1));
        projResp.EnsureSuccessStatusCode();
        var project = (await projResp.Content.ReadFromJsonAsync<ProjectDetailDto>(JsonOptions))!;
        var pages = (await clientA.GetFromJsonAsync<List<DocumentPageDto>>($"/api/v1/projects/{project.Id}/pages", JsonOptions))!;
        var page = pages[0];

        var pngBytes = CreatePngBytes(240, 160, 140);
        using (var form = new MultipartFormDataContent())
        {
            var content = new ByteArrayContent(pngBytes);
            content.Headers.ContentType = MediaTypeHeaderValue.Parse("image/png");
            form.Add(content, "files", "invoice_page.png");
            form.Add(new StringContent("Combined"), "uploadType");
            form.Add(new StringContent(page.Id.ToString()), "pageId");
            Assert.Equal(HttpStatusCode.Created, (await clientA.PostAsync($"/api/v1/projects/{project.Id}/uploads", form)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, (await clientA.PostAsJsonAsync($"/api/v1/pages/{page.Id}/detect", new DetectFragmentsRequest())).StatusCode);
        var solveResp = await clientA.PostAsJsonAsync($"/api/v1/pages/{page.Id}/reconstruct", new RunGlobalSolveRequest());
        solveResp.EnsureSuccessStatusCode();
        var solved = (await solveResp.Content.ReadFromJsonAsync<ReconstructionVersionDetailDto>(JsonOptions))!;
        var renderResp = await clientA.PostAsJsonAsync($"/api/v1/reconstructions/{solved.VersionId}/render-original", new RenderOriginalRequest());
        renderResp.EnsureSuccessStatusCode();

        // 1. Extract intelligence layer (OCR regions, extracted table, advisory category)
        var extractResp = await clientA.PostAsJsonAsync(
            $"/api/v1/projects/{project.Id}/pages/{page.Id}/intelligence/extract",
            new ExtractPageIntelligenceRequest());
        Assert.Equal(HttpStatusCode.OK, extractResp.StatusCode);
        var intel = (await extractResp.Content.ReadFromJsonAsync<PageDocumentIntelligenceDto>(JsonOptions))!;
        Assert.Equal("invoice_financial", intel.Categorization.Category);
        Assert.True(intel.Categorization.IsAdvisoryOnly);
        Assert.True(intel.TextRegions.Count >= 4);
        Assert.Single(intel.ExtractedTables);
        var amountRegion = intel.TextRegions.First(r => r.OcrText == "$420.00");
        Assert.False(amountRegion.IsUserCorrected);

        // Get persisted intelligence matches
        var getIntelResp = await clientA.GetAsync($"/api/v1/projects/{project.Id}/intelligence/pages/{page.Id}");
        Assert.Equal(HttpStatusCode.OK, getIntelResp.StatusCode);

        // 2. Correct OCR region without mutating original OcrText or pixels
        var corrResp = await clientA.PatchAsJsonAsync(
            $"/api/v1/projects/{project.Id}/intelligence/regions/{amountRegion.Id}/correct",
            new CorrectTextRegionRequest("$425.00", "Verified against ledger"));
        Assert.Equal(HttpStatusCode.OK, corrResp.StatusCode);
        var corrected = (await corrResp.Content.ReadFromJsonAsync<PageOcrTextRegionDto>(JsonOptions))!;
        Assert.Equal("$420.00", corrected.OcrText);
        Assert.Equal("$425.00", corrected.DisplayText);
        Assert.True(corrected.IsUserCorrected);
        Assert.True(corrected.OriginalPixelsPreserved);

        // Verify table CSV preview reflects corrected value AND re-extract preserves correction
        var updatedIntel = (await clientA.GetFromJsonAsync<PageDocumentIntelligenceDto>(
            $"/api/v1/projects/{project.Id}/intelligence/pages/{page.Id}", JsonOptions))!;
        Assert.Contains("$425.00", updatedIntel.ExtractedTables[0].CsvPreview);

        var reExtract = (await (await clientA.PostAsJsonAsync(
            $"/api/v1/projects/{project.Id}/pages/{page.Id}/intelligence/extract",
            new ExtractPageIntelligenceRequest())).Content.ReadFromJsonAsync<PageDocumentIntelligenceDto>(JsonOptions))!;
        Assert.Contains(reExtract.TextRegions, r => r.OcrText == "$420.00" && r.DisplayText == "$425.00" && r.IsUserCorrected);

        // 3. Project full-text search
        var searchResp = await clientA.GetAsync($"/api/v1/projects/{project.Id}/intelligence/search?q=%24425.00");
        Assert.Equal(HttpStatusCode.OK, searchResp.StatusCode);
        var search = (await searchResp.Content.ReadFromJsonAsync<ProjectSearchResponse>(JsonOptions))!;
        Assert.Equal(1, search.TotalHits);
        Assert.True(search.Hits[0].IsUserCorrected);
        Assert.Equal(1, search.Hits[0].PageNumber);

        // 4. Grounded Q&A cites exact page, fragment, and coordinates
        var qaResp = await clientA.PostAsJsonAsync(
            $"/api/v1/projects/{project.Id}/intelligence/qa",
            new AskProjectQuestionRequest("What is the total amount?"));
        Assert.Equal(HttpStatusCode.OK, qaResp.StatusCode);
        var qa = (await qaResp.Content.ReadFromJsonAsync<DocumentQaResponse>(JsonOptions))!;
        Assert.True(qa.Grounded);
        Assert.True(qa.NoUngroundedGeneration);
        Assert.Contains("$425.00", qa.Answer);
        Assert.NotEmpty(qa.Citations);

        // 5. Generate Searchable PDF and download
        var pdfResp = await clientA.PostAsJsonAsync(
            $"/api/v1/projects/{project.Id}/intelligence/searchable-pdf",
            new GenerateSearchablePdfRequest());
        Assert.Equal(HttpStatusCode.Created, pdfResp.StatusCode);
        var pdfMeta = (await pdfResp.Content.ReadFromJsonAsync<SearchablePdfResponse>(JsonOptions))!;
        Assert.True(pdfMeta.OriginalImageLayerPreserved);
        Assert.Equal(1, pdfMeta.PageCount);
        Assert.True(pdfMeta.IndexedRegionCount >= 4);

        var dlResp = await clientA.GetAsync($"/api/v1/exports/{pdfMeta.ExportId}/download");
        Assert.Equal(HttpStatusCode.OK, dlResp.StatusCode);
        Assert.Equal("application/pdf", dlResp.Content.Headers.ContentType?.MediaType);

        // 6. Strict cross-user ownership checks (403 Forbidden for User B)
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.PostAsJsonAsync(
            $"/api/v1/projects/{project.Id}/pages/{page.Id}/intelligence/extract",
            new ExtractPageIntelligenceRequest())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.GetAsync(
            $"/api/v1/projects/{project.Id}/intelligence/pages/{page.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.PatchAsJsonAsync(
            $"/api/v1/projects/{project.Id}/intelligence/regions/{corrected.Id}/correct",
            new CorrectTextRegionRequest("Hacked"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.GetAsync(
            $"/api/v1/projects/{project.Id}/intelligence/search?q=425")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.PostAsJsonAsync(
            $"/api/v1/projects/{project.Id}/intelligence/qa",
            new AskProjectQuestionRequest("Total?"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.PostAsJsonAsync(
            $"/api/v1/projects/{project.Id}/intelligence/searchable-pdf",
            new GenerateSearchablePdfRequest())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.GetAsync(
            $"/api/v1/exports/{pdfMeta.ExportId}/download")).StatusCode);
    }

    private sealed class StubIntelligenceClient(IObjectStorageService storage) : IAiDocumentIntelligenceClient
    {
        public Task<AiPageDocumentIntelligenceResult> ExtractPageAsync(AiExtractPageIntelligenceCommand cmd, CancellationToken ct)
        {
            var f = cmd.Fragments[0];
            var regions = new List<AiPageOcrTextRegionPayload>();
            int idx = 0;
            foreach (var box in f.OcrBoxes)
            {
                idx++;
                var regId = $"{f.FragmentCode.ToLowerInvariant()}-b{idx}";
                var hasCorr = cmd.PriorCorrections.TryGetValue(regId, out var corr);
                var disp = hasCorr && !string.IsNullOrWhiteSpace(corr![0]) ? corr[0]! : box.Text;
                var note = hasCorr && corr!.Count > 1 ? corr[1] : null;
                regions.Add(new AiPageOcrTextRegionPayload(
                    regId, f.FragmentId, f.FragmentCode, cmd.PageId, cmd.PageNumber,
                    box.Text, disp, box.Confidence, f.PoseX + box.BoxPolygon[0][0], f.PoseY + box.BoxPolygon[0][1],
                    100, 24, hasCorr, note, "ocr_transcription_derived", true));
            }

            var cells = new List<ExtractedTableCellDto>
            {
                new(0, 0, regions[0].DisplayText, 0.94, regions[0].PageX, regions[0].PageY, 100, 24, f.FragmentId, f.FragmentCode),
                new(0, 1, regions[1].DisplayText, 0.92, regions[1].PageX, regions[1].PageY, 100, 24, f.FragmentId, f.FragmentCode),
                new(1, 0, regions[2].DisplayText, 0.90, regions[2].PageX, regions[2].PageY, 100, 24, f.FragmentId, f.FragmentCode),
                new(1, 1, regions[3].DisplayText, 0.89, regions[3].PageX, regions[3].PageY, 100, 24, f.FragmentId, f.FragmentCode),
            };
            var csv = $"{regions[0].DisplayText},{regions[1].DisplayText}\n{regions[2].DisplayText},{regions[3].DisplayText}";
            var table = new ExtractedTableRecordDto(
                $"tbl-{cmd.PageNumber}-1", cmd.PageId, cmd.PageNumber, 2, 2, 0.91,
                regions[0].PageX, regions[0].PageY, 300, 80, cells, csv, [f.FragmentId]);
            var cat = new DocumentCategorizationSuggestionDto("invoice_financial", 0.92, true, ["invoice", "total"], "Advisory financial match.");

            return Task.FromResult(new AiPageDocumentIntelligenceResult(
                "1.0.0", cmd.PageId, cmd.PageNumber, regions, [table], cat,
                string.Join("\n", regions.Select(r => r.DisplayText)),
                "Derived text only; original pixels unchanged.", 6.0));
        }

        public Task<AiProjectSearchResult> SearchRegionsAsync(AiSearchRegionsCommand cmd, CancellationToken ct)
        {
            var q = cmd.Query.Trim().ToLowerInvariant();
            var hits = cmd.Regions
                .Where(r => r.DisplayText.ToLowerInvariant().Contains(q))
                .Select((r, i) => new AiSearchHitPayload(
                    $"hit-{i}", cmd.ProjectId, r.PageId, r.PageNumber, r.RegionId, r.FragmentId, r.FragmentCode,
                    r.DisplayText, r.DisplayText, r.IsUserCorrected, r.SourceLayer,
                    r.PageX, r.PageY, r.PageWidth, r.PageHeight, 0.95))
                .Take(cmd.Limit)
                .ToList();
            return Task.FromResult(new AiProjectSearchResult("1.0.0", cmd.ProjectId, cmd.Query, hits.Count, hits, 2.0));
        }

        public Task<AiDocumentQaResult> AnswerQuestionAsync(AiDocumentQaCommand cmd, CancellationToken ct)
        {
            var top = cmd.Regions.Last();
            var cit = new AiGroundedCitationPayload(
                "cit-1", top.PageId, top.PageNumber, top.RegionId, top.FragmentId, top.FragmentCode,
                top.DisplayText, top.PageX, top.PageY, top.PageWidth, top.PageHeight, top.Confidence, top.IsUserCorrected);
            return Task.FromResult(new AiDocumentQaResult(
                "1.0.0", cmd.ProjectId, cmd.Question,
                $"Grounded match [Page {top.PageNumber}, {top.FragmentCode}/{top.RegionId}]: \"{top.DisplayText}\"",
                [$"[Page {top.PageNumber}] {top.DisplayText}"],
                true, true, "Answer derived from indexed OCR/corrected text only; original pixels preserved.",
                [cit], 3.0));
        }

        public async Task<AiSearchablePdfResult> GenerateSearchablePdfAsync(AiGenerateSearchablePdfCommand cmd, CancellationToken ct)
        {
            var pdfKey = $"projects/{cmd.ProjectId}/exports/{cmd.ExportId}/searchable_document.pdf";
            var pdfBytes = "%PDF-1.4\n1 0 obj << /Type /Catalog >> endobj\n%%EOF"u8.ToArray();
            await storage.PutObjectAsync(pdfKey, new MemoryStream(pdfBytes), "application/pdf", ct);
            var regionCount = cmd.Pages.Sum(p => p.TextRegions.Count);
            return new AiSearchablePdfResult(
                "1.0.0", pdfKey, "searchable_document.pdf", pdfBytes.Length, new string('f', 64),
                cmd.Pages.Count, regionCount, true, 5.0);
        }

        // Ollama (Option 2) stubs disabled for now — uncomment to re-enable:
        /*
        public Task<LocalLlmStatusResponse> GetLocalLlmStatusAsync(string? modelOverride, CancellationToken ct)
            => Task.FromResult(new LocalLlmStatusResponse(
                true, true, "http://host.docker.internal:11434", modelOverride ?? "qwen2.5vl:3b", ["qwen2.5vl:3b"], "Ready"));

        public Task<LocalTextRecoveryResponse> RecoverTextAsync(AiRecoverTextCommand cmd, CancellationToken ct)
            => Task.FromResult(new LocalTextRecoveryResponse(
                true, cmd.ModelOverride ?? "qwen2.5vl:3b", cmd.OcrText, cmd.OcrText + " [recovered]",
                [new TextRecoveryChangeDto("ro", "routes", "torn seam completion", "high")],
                "AI-suggested transcript — not original verified text.", false, null, 4.0));
        */
    }

    private sealed class StubSegClient(IObjectStorageService storage) : IAiSegmentationClient
    {
        public async Task<AiDetectFragmentsResult> DetectAsync(AiDetectFragmentsCommand cmd, CancellationToken ct)
        {
            await using var src = await storage.GetObjectAsync(cmd.WorkingStorageKey, ct);
            using var ms = new MemoryStream();
            await src.CopyToAsync(ms, ct);
            var bytes = ms.ToArray();
            var aid = Guid.NewGuid().ToString("N");
            var imgKey = $"projects/{cmd.ProjectId}/pages/{cmd.PageId}/fragments/{aid}/cutout.png";
            var maskKey = $"projects/{cmd.ProjectId}/pages/{cmd.PageId}/fragments/{aid}/mask.png";
            await storage.PutObjectAsync(imgKey, new MemoryStream(bytes), "image/png", ct);
            await storage.PutObjectAsync(maskKey, new MemoryStream(bytes), "image/png", ct);
            var item = new AiStoredFragmentArtifact(aid, imgKey, maskKey, new AiFragmentMetadataPayload(
                1, new FragmentBoundingBoxDto(0, 0, 200, 120),
                [[0, 0], [200, 0], [200, 120], [0, 120]], [[0, 0], [200, 0], [200, 120], [0, 120]],
                [[1, 0, 0], [0, 1, 0], [0, 0, 1]], [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
                200, 120, 24000, 640, "straight", 0.0, 95.0, false, false));
            return new AiDetectFragmentsResult("1.0.0", 240, 160, "light", $"projects/{cmd.ProjectId}/overlay.png", [item], 4.0);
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
            var geo = new GeometryFeaturesDto(24000, 640, 200, 120, 1.67, [100, 60], [0, 0, 200, 120], 24000, 0.99, 0, 4, [[0, 0], [200, 0], [200, 120], [0, 120]], 40, 0.01, 0.01, 4);
            var edges = new EdgeFeaturesDto("straight", 1.0, 0.0, 4, [new BoundaryEdgeSegmentDto(0, [200, 0], [200, 120], 120, 90, 0.01, 0.01, 0.02, "straight", 0.95, new double[16], [240, 240, 240], 2.0)]);
            var visual = new VisualFeaturesDto(new double[24], [85, 0, 2], [4, 1, 1], [[240, 240, 240]], new double[8], new double[8], 10.0, 1.0, 4, [0.25, 0.25, 0.25, 0.25], 2, 1, 1, 0.02, 0.12, 0.0, [], ["table"]);
            var boxes = new List<OcrTextBoxDto>
            {
                new("Invoice Item", 0.94, [[10, 10], [100, 10], [100, 34], [10, 34]], [55, 22], 0, 0),
                new("Total", 0.92, [[120, 10], [190, 10], [190, 34], [120, 34]], [155, 22], 0, 0),
                new("Kit", 0.90, [[10, 50], [90, 50], [90, 74], [10, 74]], [50, 62], 0, 0),
                new("$420.00", 0.89, [[120, 50], [190, 50], [190, 74], [120, 74]], [155, 62], 0, 0),
            };
            var ocr = new OcrResultDto(true, "stub", "latin", "Invoice Item Total\nKit $420.00", 0.91, 4, 0, boxes, "ok", "None", null);
            var quality = new FeatureQualityIndicatorsDto(0.95, [], 0.99, true, false);
            return new AiExtractFeaturesResult(dbgKey, new AiFragmentFeatureReport(cmd.FragmentId.ToString(), cmd.FragmentCode, "1.0.0", "hash", geo, edges, visual, ocr, quality, 4.0));
        }
    }

    private sealed class StubMatchClient : IAiMatchingClient
    {
        public Task<AiRunMatchingResult> RunMatchingAsync(AiRunMatchingCommand command, CancellationToken ct) =>
            Task.FromResult(new AiRunMatchingResult("1.0.0", command.Fragments.Count, 0, 0, [], 1.0));
    }

    private sealed class StubSolveClient : IAiReconstructionClient
    {
        public Task<AiGlobalSolveResult> SolveLayoutAsync(AiSolveLayoutCommand cmd, CancellationToken ct)
        {
            var f = cmd.Fragments[0];
            var p = new AiPlacedFragmentPoseResult(f.FragmentId, f.FragmentCode, 20.0, 20.0, 0.0, 1.0, 0.95, false, false, "automatic", "C01", false, []);
            var bounds = new CanvasBoundsDto(0, 0, 240, 160, 240, 160, false, null, null, false);
            var alt = new AiAlternativeLayoutResult(0, 1, 0, 0.95, 0, "Primary", [p], [], bounds);
            var diag = new SolverDiagnosticsDto(1, 1, 0, 0, 1, 0, 1, 0, 0, 0, 0.95, 0.0, false, []);
            return Task.FromResult(new AiGlobalSolveResult("1.0.0", [p], [], [new ConnectedComponentDto("C01", [f.FragmentId], [], 0.95, [20, 20, 200, 120])], [], [alt], bounds, diag, 2.0));
        }
    }

    private sealed class StubRenderClient(IObjectStorageService storage) : IAiRenderingClient
    {
        public async Task<AiRenderOriginalResult> RenderOriginalAsync(AiRenderOriginalCommand cmd, CancellationToken ct)
        {
            var png = CreatePngBytes(240, 160, 210);
            var origKey = $"projects/{cmd.ProjectId}/pages/{cmd.PageId}/reconstructions/{cmd.VersionId}/original_composite.png";
            var prevKey = $"projects/{cmd.ProjectId}/pages/{cmd.PageId}/reconstructions/{cmd.VersionId}/diagnostics_preview.png";
            await storage.PutObjectAsync(origKey, new MemoryStream(png), "image/png", ct);
            await storage.PutObjectAsync(prevKey, new MemoryStream(png), "image/png", ct);
            var prov = cmd.Placements.Select(p => new FragmentProvenanceRecordDto(
                p.FragmentId, p.FragmentCode, p.SourceUploadId, p.SourceUploadChecksum, p.ImageStorageKey, p.MaskStorageKey,
                p.X, p.Y, p.Rotation, p.Scale, [[1, 0, p.X], [0, 1, p.Y]], 24000, 24000, 0, 0, [0, 0, 200, 120])).ToList();
            var val = new RenderValidationReportDto(true, false, [], 0, 0.0, [], [], 0, 1, 0, [], 24000, 14400, 0.6, []);
            var summary = new PixelProvenanceSummaryDto(24000, 24000, 0, ["up"], ["sha"], cmd.Config.Interpolation);
            var report = new AiOriginalPixelRenderReportPayload("1.0.0", "top_left_origin", 1.0, 240, 160, new string('a', 64), new string('b', 64), val, prov, summary, 4.0);
            return new AiRenderOriginalResult(origKey, prevKey, report);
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
        using var img = new Image<Rgba32>(width, height, new Rgba32(seed, 190, 210, 255));
        using var ms = new MemoryStream();
        img.SaveAsPng(ms);
        return ms.ToArray();
    }

    private static Dictionary<string, string> LoadDotEnv()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var envPath = Path.Combine(root, ".env");
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!File.Exists(envPath)) return dict;
        foreach (var raw in File.ReadAllLines(envPath))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var idx = line.IndexOf('=');
            if (idx > 0) dict[line[..idx].Trim()] = line[(idx + 1)..].Trim();
        }
        return dict;
    }
}
