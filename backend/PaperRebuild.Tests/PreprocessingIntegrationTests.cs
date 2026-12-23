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
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Enums;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace PaperRebuild.Tests;

public sealed class PreprocessingIntegrationTests : IAsyncLifetime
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
        _testBucket = $"paperrebuild-pre-test-{Guid.NewGuid():N}";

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
                services.AddScoped<IAiPreprocessingClient, DeterministicStubAiClient>();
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
                // Ignore MinIO test bucket cleanup failure.
            }
            _s3Client.Dispose();
        }

        await _testDb.DisposeAsync();
    }

    [Fact]
    public async Task PreprocessUpload_PersistsReport_DerivedMinioAssets_PreservesOriginal_And_EnforcesOwnership()
    {
        using var clientA = _factory.CreateClient();
        using var clientB = _factory.CreateClient();

        await RegisterAndAuthAsync(clientA, "preproc-a@example.local");
        await RegisterAndAuthAsync(clientB, "preproc-b@example.local");

        var projectResp = await clientA.PostAsJsonAsync("/api/v1/projects", new CreateProjectRequest(
            Name: "Preprocess Project",
            InputMode: InputMode.Mixed,
            OutputMode: OutputMode.Both,
            PageMode: PageMode.Single,
            CutType: CutType.Mixed,
            InitialPageCount: 1));
        projectResp.EnsureSuccessStatusCode();
        var project = (await projectResp.Content.ReadFromJsonAsync<ProjectDetailDto>(JsonOptions))!;

        var pngBytes = CreatePngBytes(64, 64, 42);
        var originalHash = Convert.ToHexStringLower(SHA256.HashData(pngBytes));

        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(pngBytes);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse("image/png");
        form.Add(content, "files", "frag_quality.png");
        form.Add(new StringContent("Individual"), "uploadType");

        var uploadResp = await clientA.PostAsync($"/api/v1/projects/{project.Id}/uploads", form);
        Assert.Equal(HttpStatusCode.Created, uploadResp.StatusCode);
        var batch = (await uploadResp.Content.ReadFromJsonAsync<BatchUploadResponse>(JsonOptions))!;
        var upload = Assert.Single(batch.Uploaded);

        // Before preprocessing, quality endpoint returns 404
        var preBeforeResp = await clientA.GetAsync($"/api/v1/uploads/{upload.Id}/quality");
        Assert.Equal(HttpStatusCode.NotFound, preBeforeResp.StatusCode);

        // Run single-upload preprocessing
        var runResp = await clientA.PostAsJsonAsync($"/api/v1/uploads/{upload.Id}/preprocess", new PreprocessUploadRequest());
        Assert.Equal(HttpStatusCode.OK, runResp.StatusCode);
        var report = (await runResp.Content.ReadFromJsonAsync<UploadQualityReportDto>(JsonOptions))!;
        Assert.Equal("1.0.0", report.AlgorithmVersion);
        Assert.Equal(originalHash, report.SourceSha256);
        Assert.Equal(QualityStatus.Warning, report.QualityStatus);
        Assert.Equal(64.5, report.QualityScore);
        Assert.Single(report.Warnings);

        // Subsequent GET quality + GET upload summary match cleanly
        var fetchedReport = await clientA.GetFromJsonAsync<UploadQualityReportDto>($"/api/v1/uploads/{upload.Id}/quality", JsonOptions);
        Assert.NotNull(fetchedReport);
        Assert.Equal(report.WorkingSha256, fetchedReport.WorkingSha256);

        var updatedUpload = await clientA.GetFromJsonAsync<UploadDto>($"/api/v1/uploads/{upload.Id}", JsonOptions);
        Assert.NotNull(updatedUpload);
        Assert.True(updatedUpload.HasPreprocessingResult);
        Assert.Equal(QualityStatus.Warning, updatedUpload.QualityStatus);
        Assert.Equal(1, updatedUpload.WarningCount);

        // Derived thumbnail and preview download 200; original bytes untouched
        var thumbResp = await clientA.GetAsync($"/api/v1/uploads/{upload.Id}/thumbnail");
        Assert.Equal(HttpStatusCode.OK, thumbResp.StatusCode);
        Assert.Equal("image/png", thumbResp.Content.Headers.ContentType?.MediaType);

        var origResp = await clientA.GetAsync($"/api/v1/uploads/{upload.Id}/content?workingCopy=false");
        Assert.Equal(HttpStatusCode.OK, origResp.StatusCode);
        Assert.Equal(pngBytes, await origResp.Content.ReadAsByteArrayAsync());

        // Cross-user ownership enforcement (403)
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.PostAsJsonAsync($"/api/v1/uploads/{upload.Id}/preprocess", new PreprocessUploadRequest())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.GetAsync($"/api/v1/uploads/{upload.Id}/quality")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.GetAsync($"/api/v1/uploads/{upload.Id}/thumbnail")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.PostAsJsonAsync($"/api/v1/projects/{project.Id}/preprocess", new PreprocessUploadRequest())).StatusCode);

        // Project-level batch preprocess hits deterministic cache cleanly
        var batchPre = await clientA.PostAsJsonAsync($"/api/v1/projects/{project.Id}/preprocess", new PreprocessUploadRequest());
        Assert.Equal(HttpStatusCode.OK, batchPre.StatusCode);
        var batchBody = (await batchPre.Content.ReadFromJsonAsync<BatchPreprocessResponse>(JsonOptions))!;
        Assert.Equal(1, batchBody.TotalSucceeded);
    }

    private sealed class DeterministicStubAiClient(IObjectStorageService storage) : IAiPreprocessingClient
    {
        public async Task<AiAnalyzeUploadResult> AnalyzeAsync(AiAnalyzeUploadCommand command, CancellationToken cancellationToken)
        {
            await using var src = await storage.GetObjectAsync(command.StorageKey, cancellationToken);
            using var ms = new MemoryStream();
            await src.CopyToAsync(ms, cancellationToken);
            var origBytes = ms.ToArray();
            var actualSha = Convert.ToHexStringLower(SHA256.HashData(origBytes));

            var prefix = $"projects/{command.ProjectId}/uploads/{command.UploadId}/preprocessed/v1";
            var workingKey = $"{prefix}/working.png";
            var previewKey = $"{prefix}/preview.png";
            var thumbKey = $"{prefix}/thumbnail.png";

            await storage.PutObjectAsync(workingKey, new MemoryStream(origBytes), "image/png", cancellationToken);
            await storage.PutObjectAsync(previewKey, new MemoryStream(origBytes), "image/png", cancellationToken);
            await storage.PutObjectAsync(thumbKey, new MemoryStream(origBytes), "image/png", cancellationToken);

            var metrics = new QualityMetricsDto(
                OriginalWidth: 64,
                OriginalHeight: 64,
                WorkingWidth: 64,
                WorkingHeight: 64,
                Channels: 3,
                ColorMode: "RGB",
                ExifOrientation: 1,
                BlurLaplacianVariance: 42.0,
                SharpnessScore: 0.45,
                MeanBrightness: 135.0,
                UnderexposedRatio: 0.0,
                OverexposedRatio: 0.0,
                ExposureScore: 0.9,
                ContrastRms: 36.0,
                DynamicRangeP5P95: 120.0,
                ContrastScore: 0.85,
                GlareRatio: 0.0,
                GlareScore: 1.0,
                ShadowImbalance: 0.05,
                ShadowScore: 0.9,
                BackgroundUniformity: 0.92,
                EstimatedForegroundRatio: 0.5,
                PaperBackgroundContrast: 48.0,
                PerspectiveSkewDeg: 1.2,
                PerspectiveDistortionScore: 0.95,
                PerspectiveCorrected: false,
                QualityScore: 64.5,
                QualityStatus: "warning");

            var warnings = new List<QualityWarningDto>
            {
                new("LOW_RESOLUTION", "warning", "min_dimension_px", 64, 400, "Image resolution is low.", "Capture closer to the fragment.")
            };

            var tf = new CoordinateTransformDto(
                64, 64, 1, 64, 64, 64, 64,
                [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
                [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
                ["decode:PNG:RGB", "color_normalize:RGB->sRGB"]);

            return new AiAnalyzeUploadResult(
                command.StorageKey,
                workingKey,
                previewKey,
                thumbKey,
                actualSha,
                "1.0.0",
                new string('a', 64),
                actualSha,
                metrics,
                warnings,
                ["Capture closer to the fragment."],
                tf,
                14.2);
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
        using var img = new Image<Rgba32>(width, height, new Rgba32(seed, 120, 210, 255));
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
