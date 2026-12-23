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
using PaperRebuild.Application.Common;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Enums;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace PaperRebuild.Tests;

public sealed class MatchingIntegrationTests : IAsyncLifetime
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
        _testBucket = $"paperrebuild-match-test-{Guid.NewGuid():N}";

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
                services.AddScoped<IAiSegmentationClient, StubTwoFragSegClient>();
                services.RemoveAll<IAiFeatureClient>();
                services.AddScoped<IAiFeatureClient, StubFeatureClient>();
                services.RemoveAll<IAiMatchingClient>();
                services.AddScoped<IAiMatchingClient, DeterministicStubMatchingClient>();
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
    public async Task RunMatching_AutoExtractsFeatures_PersistsTopKCandidates_ReviewTransitions_And_Ownership()
    {
        using var clientA = _factory.CreateClient();
        using var clientB = _factory.CreateClient();

        await RegisterAndAuthAsync(clientA, "match-a@example.local");
        await RegisterAndAuthAsync(clientB, "match-b@example.local");

        var projectResp = await clientA.PostAsJsonAsync("/api/v1/projects", new CreateProjectRequest(
            Name: "Pairwise Matching Project",
            InputMode: InputMode.Combined,
            OutputMode: OutputMode.Both,
            PageMode: PageMode.Single,
            CutType: CutType.Mixed,
            InitialPageCount: 1));
        projectResp.EnsureSuccessStatusCode();
        var project = (await projectResp.Content.ReadFromJsonAsync<ProjectDetailDto>(JsonOptions))!;
        var page = Assert.Single((await clientA.GetFromJsonAsync<List<DocumentPageDto>>($"/api/v1/projects/{project.Id}/pages", JsonOptions))!);

        var pngBytes = CreatePngBytes(220, 140, 88);
        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(pngBytes);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse("image/png");
        form.Add(content, "files", "two_fragments.png");
        form.Add(new StringContent("Combined"), "uploadType");
        form.Add(new StringContent(page.Id.ToString()), "pageId");

        var upResp = await clientA.PostAsync($"/api/v1/projects/{project.Id}/uploads", form);
        Assert.Equal(HttpStatusCode.Created, upResp.StatusCode);

        var detResp = await clientA.PostAsJsonAsync($"/api/v1/pages/{page.Id}/detect", new DetectFragmentsRequest());
        Assert.Equal(HttpStatusCode.OK, detResp.StatusCode);

        // Run matching directly (should auto-extract missing features & store completed matching job + candidate)
        var matchResp = await clientA.PostAsJsonAsync($"/api/v1/pages/{page.Id}/match", new RunMatchingRequest(
            IdempotencyKey: "match-key-1"));
        Assert.Equal(HttpStatusCode.OK, matchResp.StatusCode);
        var matched = (await matchResp.Content.ReadFromJsonAsync<RunMatchingResponse>(JsonOptions))!;
        Assert.Equal(JobStatus.Completed, matched.Job.Status);
        var cand = Assert.Single(matched.Candidates);
        Assert.Equal(0.892, cand.Score);
        Assert.Equal("high", cand.ScoreBreakdown.ConfidenceTier);
        Assert.Equal(CandidateMatchStatus.Proposed, cand.Status);

        // Idempotency replay returns same job without duplicate records
        var replayResp = await clientA.PostAsJsonAsync($"/api/v1/pages/{page.Id}/match", new RunMatchingRequest(
            IdempotencyKey: "match-key-1"));
        Assert.Equal(HttpStatusCode.OK, replayResp.StatusCode);
        var replayed = (await replayResp.Content.ReadFromJsonAsync<RunMatchingResponse>(JsonOptions))!;
        Assert.Equal(matched.Job.Id, replayed.Job.Id);

        // Query job matches & page latest matches
        var jobMatches = await clientA.GetFromJsonAsync<PagedResult<CandidateMatchDto>>($"/api/v1/jobs/{matched.Job.Id}/matches", JsonOptions);
        Assert.Single(jobMatches!.Items);

        // Accept match status cleanly
        var patchResp = await clientA.PatchAsJsonAsync($"/api/v1/matches/{cand.Id}",
            new UpdateCandidateMatchStatusRequest(CandidateMatchStatus.Accepted));
        Assert.Equal(HttpStatusCode.OK, patchResp.StatusCode);
        var accepted = (await patchResp.Content.ReadFromJsonAsync<CandidateMatchDto>(JsonOptions))!;
        Assert.Equal(CandidateMatchStatus.Accepted, accepted.Status);

        // Ownership checks (403)
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.PostAsJsonAsync($"/api/v1/pages/{page.Id}/match", new RunMatchingRequest())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.GetAsync($"/api/v1/pages/{page.Id}/matches")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.GetAsync($"/api/v1/jobs/{matched.Job.Id}/matches")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.PatchAsJsonAsync($"/api/v1/matches/{cand.Id}",
            new UpdateCandidateMatchStatusRequest(CandidateMatchStatus.Rejected))).StatusCode);
    }

    private sealed class StubTwoFragSegClient(IObjectStorageService storage) : IAiSegmentationClient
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
                    i, new FragmentBoundingBoxDto(0, 0, 100, 120),
                    [[0, 0], [100, 0], [100, 120], [0, 120]], [[0, 0], [100, 0], [100, 120], [0, 120]],
                    [[1, 0, 0], [0, 1, 0], [0, 0, 1]], [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
                    100, 120, 12000, 440, "irregular", 0.0, 90.0, false, false)));
            }

            return new AiDetectFragmentsResult(
                "1.0.0", 220, 140, "dark_matte", $"projects/{cmd.ProjectId}/uploads/{cmd.UploadId}/segmentation/overlay.png",
                list, 9.0);
        }

        public Task<AiStoredFragmentArtifact> ExtractPolygonAsync(AiExtractPolygonCommand c, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<AiStoredFragmentArtifact>> SplitAsync(AiSplitFragmentCommand c, CancellationToken ct) => throw new NotSupportedException();
        public Task<AiStoredFragmentArtifact> MergeAsync(AiMergeFragmentsCommand c, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class StubFeatureClient(IObjectStorageService storage) : IAiFeatureClient
    {
        public async Task<AiExtractFeaturesResult> ExtractAsync(AiExtractFeaturesCommand cmd, CancellationToken ct)
        {
            var dbgKey = $"projects/{cmd.ProjectId}/pages/{cmd.PageId}/fragments/{cmd.FragmentId}/features/v1/debug_overlay.png";
            await storage.PutObjectAsync(dbgKey, new MemoryStream([1, 2, 3]), "image/png", ct);
            var geo = new GeometryFeaturesDto(12000, 440, 100, 120, 0.83, [50, 60], [0, 0, 100, 120], 12000, 0.92, 0, 4,
                [[0, 0], [100, 0], [100, 120], [0, 120]], 440, 0.01, 0.01, 4);
            var edges = new EdgeFeaturesDto("irregular", 0.25, 0.75, 4, [
                new BoundaryEdgeSegmentDto(0, [100, 0], [100, 120], 120, 90, 0.05, 0.02, 2.5, "irregular", 0.9, new double[16], [235, 232, 226], 6.0)
            ]);
            var visual = new VisualFeaturesDto(new double[24], [210, 128, 128], [10, 2, 2], [[235, 232, 226]], new double[8], new double[8],
                14.0, 1.9, 8, [0.25, 0.25, 0.25, 0.25], 0, 0, 0, 0.02, 0.04, 0.01, [], ["text_or_handwriting_candidate"]);
            var ocr = new OcrResultDto(true, "paddleocr_onnx_ppocrv4", "latin", "", 0, 0, 0, [], "no_text_detected", "OCR evidence only.", null);
            var qi = new FeatureQualityIndicatorsDto(82.0, ["ocr:no_text_detected"], 0.92, true, false);
            return new AiExtractFeaturesResult(dbgKey, new AiFragmentFeatureReport(
                cmd.FragmentId.ToString(), cmd.FragmentCode, "1.0.0", new string('b', 64), geo, edges, visual, ocr, qi, 8.0));
        }
    }

    private sealed class DeterministicStubMatchingClient : IAiMatchingClient
    {
        public Task<AiRunMatchingResult> RunMatchingAsync(AiRunMatchingCommand command, CancellationToken cancellationToken)
        {
            var a = command.Fragments[0];
            var b = command.Fragments[1];
            var cand = new AiCandidateMatchItem(
                a.FragmentId,
                b.FragmentId,
                a.FragmentCode,
                b.FragmentCode,
                1,
                "irregular",
                "irregular",
                0.892,
                new ScoreBreakdownDto(
                    0.94, 0.91, 0.82, null, 0.88,
                    ["geometry", "edge", "visual", "color"],
                    ["ocr"],
                    new Dictionary<string, double> { ["geometry"] = 0.3, ["edge"] = 0.25, ["visual"] = 0.2, ["color"] = 0.1 },
                    "Experimental weights",
                    0.892,
                    "high",
                    ["complementary_torn_contour"]),
                new PairwiseTransformDto(0, 2, 0.0, [100.0, 0.0], 1.0, [100.0, 60.0], [0.0, 60.0], 120.0, 0.0));

            return Task.FromResult(new AiRunMatchingResult("1.0.0", command.Fragments.Count, 1, 0, [cand], 11.5));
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
