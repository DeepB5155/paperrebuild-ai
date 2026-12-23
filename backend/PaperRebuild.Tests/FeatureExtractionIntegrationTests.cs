using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.Common;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Enums;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace PaperRebuild.Tests;

public sealed class FeatureExtractionIntegrationTests : IAsyncLifetime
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
        _testBucket = $"paperrebuild-feat-test-{Guid.NewGuid():N}";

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
                services.AddScoped<IAiFeatureClient, DeterministicStubFeatureClient>();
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
    public async Task ExtractFeaturesAndOcr_PersistsVersionedPayload_DebugImage_Summary_And_Ownership()
    {
        using var clientA = _factory.CreateClient();
        using var clientB = _factory.CreateClient();

        await RegisterAndAuthAsync(clientA, "feat-a@example.local");
        await RegisterAndAuthAsync(clientB, "feat-b@example.local");

        var projectResp = await clientA.PostAsJsonAsync("/api/v1/projects", new CreateProjectRequest(
            Name: "Features OCR Project",
            InputMode: InputMode.Individual,
            OutputMode: OutputMode.Both,
            PageMode: PageMode.Single,
            CutType: CutType.Mixed,
            InitialPageCount: 1));
        projectResp.EnsureSuccessStatusCode();
        var project = (await projectResp.Content.ReadFromJsonAsync<ProjectDetailDto>(JsonOptions))!;
        var pages = await clientA.GetFromJsonAsync<List<DocumentPageDto>>($"/api/v1/projects/{project.Id}/pages", JsonOptions);
        var page = Assert.Single(pages!);

        var pngBytes = CreatePngBytes(180, 120, 55);
        var origSha = Convert.ToHexStringLower(SHA256.HashData(pngBytes));

        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(pngBytes);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse("image/png");
        form.Add(content, "files", "invoice_piece.png");
        form.Add(new StringContent("Individual"), "uploadType");
        form.Add(new StringContent(page.Id.ToString()), "pageId");

        var uploadResp = await clientA.PostAsync($"/api/v1/projects/{project.Id}/uploads", form);
        Assert.Equal(HttpStatusCode.Created, uploadResp.StatusCode);
        var upload = Assert.Single((await uploadResp.Content.ReadFromJsonAsync<BatchUploadResponse>(JsonOptions))!.Uploaded);

        var detResp = await clientA.PostAsJsonAsync($"/api/v1/pages/{page.Id}/detect", new DetectFragmentsRequest());
        Assert.Equal(HttpStatusCode.OK, detResp.StatusCode);
        var frag = Assert.Single((await detResp.Content.ReadFromJsonAsync<DetectFragmentsResponse>(JsonOptions))!.Fragments);

        // Before extraction, GET features returns 404
        Assert.Equal(HttpStatusCode.NotFound, (await clientA.GetAsync($"/api/v1/fragments/{frag.Id}/features")).StatusCode);

        // Extract for page
        var pageFeatResp = await clientA.PostAsJsonAsync($"/api/v1/pages/{page.Id}/extract-features", new ExtractFeaturesRequest());
        Assert.Equal(HttpStatusCode.OK, pageFeatResp.StatusCode);
        var pageFeat = (await pageFeatResp.Content.ReadFromJsonAsync<ExtractPageFeaturesResponse>(JsonOptions))!;
        Assert.Equal(1, pageFeat.TotalExtracted);
        var feat = Assert.Single(pageFeat.Features);
        Assert.Equal("1.0.0", feat.FeatureVersion);
        Assert.Equal("CONTRACT CLAUSE 14", feat.OcrText);
        Assert.True(feat.HasDebugOverlay);
        Assert.Equal(0.94, feat.Ocr.MeanConfidence);
        Assert.True(feat.QualityIndicators.BackgroundLeakPrevented);

        // Verify fragment list now surfaces OCR preview & feature quality score
        var listedFrags = await clientA.GetFromJsonAsync<PagedResult<FragmentDetailDto>>($"/api/v1/pages/{page.Id}/fragments", JsonOptions);
        var fragSummary = Assert.Single(listedFrags!.Items);
        Assert.True(fragSummary.HasFeatures);
        Assert.Equal("CONTRACT CLAUSE 14", fragSummary.OcrPreview);
        Assert.Equal(0.94, fragSummary.OcrConfidence);

        // Debug image downloads HTTP 200 & original upload bytes untouched
        var debugResp = await clientA.GetAsync($"/api/v1/fragments/{frag.Id}/features/debug-image");
        Assert.Equal(HttpStatusCode.OK, debugResp.StatusCode);
        var origResp = await clientA.GetAsync($"/api/v1/uploads/{upload.Id}/content?workingCopy=false");
        Assert.Equal(origSha, Convert.ToHexStringLower(SHA256.HashData(await origResp.Content.ReadAsByteArrayAsync())));

        // Ownership checks (403)
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.PostAsJsonAsync($"/api/v1/fragments/{frag.Id}/extract-features", new ExtractFeaturesRequest())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.GetAsync($"/api/v1/fragments/{frag.Id}/features")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.GetAsync($"/api/v1/fragments/{frag.Id}/features/debug-image")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.GetAsync($"/api/v1/pages/{page.Id}/features")).StatusCode);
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
            return new AiDetectFragmentsResult(
                "1.0.0", 180, 120, "dark_matte", $"projects/{cmd.ProjectId}/uploads/{cmd.UploadId}/segmentation/overlay.png",
                [new AiStoredFragmentArtifact(aid, imgKey, maskKey, new AiFragmentMetadataPayload(
                    1, new FragmentBoundingBoxDto(0, 0, 180, 120),
                    [[0, 0], [180, 0], [180, 120], [0, 120]], [[0, 0], [180, 0], [180, 120], [0, 120]],
                    [[1, 0, 0], [0, 1, 0], [0, 0, 1]], [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
                    180, 120, 21600, 600, "straight", 0.0, 91.0, false, false))],
                10.0);
        }

        public Task<AiStoredFragmentArtifact> ExtractPolygonAsync(AiExtractPolygonCommand c, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<AiStoredFragmentArtifact>> SplitAsync(AiSplitFragmentCommand c, CancellationToken ct) => throw new NotSupportedException();
        public Task<AiStoredFragmentArtifact> MergeAsync(AiMergeFragmentsCommand c, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class DeterministicStubFeatureClient(IObjectStorageService storage) : IAiFeatureClient
    {
        public async Task<AiExtractFeaturesResult> ExtractAsync(AiExtractFeaturesCommand cmd, CancellationToken ct)
        {
            await using var src = await storage.GetObjectAsync(cmd.ImageStorageKey, ct);
            using var ms = new MemoryStream();
            await src.CopyToAsync(ms, ct);
            var debugKey = $"projects/{cmd.ProjectId}/pages/{cmd.PageId}/fragments/{cmd.FragmentId}/features/v1/debug_overlay.png";
            await storage.PutObjectAsync(debugKey, new MemoryStream(ms.ToArray()), "image/png", ct);

            var geo = new GeometryFeaturesDto(
                21600, 600, 180, 120, 1.5, [90, 60], [0, 0, 180, 120], 21600, 1.0, 0.0, 4,
                [[0, 0], [180, 0], [180, 120], [0, 120]], 600, 0.0, 0.0, 4);
            var edges = new EdgeFeaturesDto("straight", 1.0, 0.0, 4, [
                new BoundaryEdgeSegmentDto(0, [0, 0], [180, 0], 180, 0, 0, 0, 0.2, "straight", 0.98, new double[16], [235, 232, 228], 4.2)
            ]);
            var visual = new VisualFeaturesDto(
                new double[24], [210, 128, 128], [12, 2, 2], [[235, 232, 228]], new double[8], new double[8],
                18.5, 2.1, 14, [0.25, 0.25, 0.25, 0.25], 2, 1, 1, 0.04, 0.08, 0.05,
                [new LineAnchorDto("horizontal", 10, 60, 170, 60, 160)], ["tabular", "text_or_handwriting_candidate"]);
            var ocr = new OcrResultDto(
                true, "paddleocr_onnx_ppocrv4", "latin", "CONTRACT CLAUSE 14", 0.94, 1, 0.0,
                [new OcrTextBoxDto("CONTRACT CLAUSE 14", 0.94, [[20, 40], [160, 40], [160, 75], [20, 75]], [90, 57.5], 0.0, 0)],
                "completed", "OCR is supporting evidence only.", null);
            var qi = new FeatureQualityIndicatorsDto(88.5, [], 1.0, true, false);

            var rep = new AiFragmentFeatureReport(
                cmd.FragmentId.ToString(), cmd.FragmentCode, "1.0.0", new string('f', 64), geo, edges, visual, ocr, qi, 18.4);
            return new AiExtractFeaturesResult(debugKey, rep);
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
        using var img = new Image<Rgba32>(width, height, new Rgba32(seed, 160, 210, 255));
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
