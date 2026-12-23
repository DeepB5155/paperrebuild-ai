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

public sealed class ReconstructionEditorIntegrationTests : IAsyncLifetime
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
        _testBucket = $"paperrebuild-editor-test-{Guid.NewGuid():N}";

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
    public async Task ManualSave_ConflictHandling_Compare_Restore_Review_And_Ownership()
    {
        using var clientA = _factory.CreateClient();
        using var clientB = _factory.CreateClient();

        await RegisterAndAuthAsync(clientA, "editor-a@example.local");
        await RegisterAndAuthAsync(clientB, "editor-b@example.local");

        var projectResp = await clientA.PostAsJsonAsync("/api/v1/projects", new CreateProjectRequest(
            Name: "Manual Editor Project",
            InputMode: InputMode.Combined,
            OutputMode: OutputMode.Original,
            PageMode: PageMode.Single,
            CutType: CutType.Irregular,
            InitialPageCount: 1));
        projectResp.EnsureSuccessStatusCode();
        var project = (await projectResp.Content.ReadFromJsonAsync<ProjectDetailDto>(JsonOptions))!;
        var page = Assert.Single((await clientA.GetFromJsonAsync<List<DocumentPageDto>>($"/api/v1/projects/{project.Id}/pages", JsonOptions))!);

        var pngBytes = CreatePngBytes(240, 180, 118);
        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(pngBytes);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse("image/png");
        form.Add(content, "files", "editor_source.png");
        form.Add(new StringContent("Combined"), "uploadType");
        form.Add(new StringContent(page.Id.ToString()), "pageId");

        var upResp = await clientA.PostAsync($"/api/v1/projects/{project.Id}/uploads", form);
        Assert.Equal(HttpStatusCode.Created, upResp.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await clientA.PostAsJsonAsync($"/api/v1/pages/{page.Id}/detect", new DetectFragmentsRequest())).StatusCode);

        var solveResp = await clientA.PostAsJsonAsync($"/api/v1/pages/{page.Id}/reconstruct", new RunGlobalSolveRequest());
        Assert.Equal(HttpStatusCode.OK, solveResp.StatusCode);
        var v1 = (await solveResp.Content.ReadFromJsonAsync<ReconstructionVersionDetailDto>(JsonOptions))!;
        Assert.Equal(1, v1.VersionNumber);

        // Correct deliberate automatic offset in manual save (Version 2)
        var p0 = v1.Placements[0];
        var p1 = v1.Placements[1];
        var editInputs = new List<EditablePlacementInput>
        {
            new(p0.FragmentId, p0.X, p0.Y, p0.Rotation, p0.Scale, true, false, "automatic"),
            new(p1.FragmentId, p1.X + 42.0, p1.Y - 12.0, 90.0, 1.0, false, false, "manual")
        };

        var v2Resp = await clientA.PostAsJsonAsync(
            $"/api/v1/reconstructions/{v1.VersionId}/manual-save",
            new SaveManualReconstructionRequest(editInputs, ExpectedLatestVersionNumber: 1, Notes: "Fixed alignment"));
        Assert.Equal(HttpStatusCode.OK, v2Resp.StatusCode);
        var v2 = (await v2Resp.Content.ReadFromJsonAsync<ReconstructionVersionDetailDto>(JsonOptions))!;
        Assert.Equal(2, v2.VersionNumber);
        Assert.Equal("manual", v2.Placements.Single(x => x.FragmentId == p1.FragmentId).PlacementSource);
        Assert.Equal(p1.X + 42.0, v2.Placements.Single(x => x.FragmentId == p1.FragmentId).X);

        // Stale autosave with ExpectedLatestVersionNumber=1 must return 409 Conflict
        var staleResp = await clientA.PostAsJsonAsync(
            $"/api/v1/reconstructions/{v1.VersionId}/manual-save",
            new SaveManualReconstructionRequest(editInputs, ExpectedLatestVersionNumber: 1, IsAutosave: true));
        Assert.Equal(HttpStatusCode.Conflict, staleResp.StatusCode);

        // Compare Version 1 vs Version 2
        var diff = await clientA.GetFromJsonAsync<ReconstructionVersionDiffDto>(
            $"/api/v1/reconstructions/{v1.VersionId}/compare/{v2.VersionId}", JsonOptions);
        Assert.Equal(1, diff!.VersionANumber);
        Assert.Equal(2, diff.VersionBNumber);
        Assert.Equal(1, diff.MovedCount);
        Assert.Equal(1, diff.LockChangedCount);

        // Mark fragment p1 reviewed on Version 2 -> Version 3
        var revResp = await clientA.PostAsJsonAsync(
            $"/api/v1/reconstructions/{v2.VersionId}/fragments/{p1.FragmentId}/review",
            new MarkPlacementReviewedRequest(true, true, "Seam verified cleanly", ExpectedLatestVersionNumber: 2));
        Assert.Equal(HttpStatusCode.OK, revResp.StatusCode);
        var v3 = (await revResp.Content.ReadFromJsonAsync<ReconstructionVersionDetailDto>(JsonOptions))!;
        Assert.Equal(3, v3.VersionNumber);
        var reviewedP1 = v3.Placements.Single(x => x.FragmentId == p1.FragmentId);
        Assert.True(reviewedP1.IsVerified);
        Assert.True(reviewedP1.IsLocked);

        // Restore earlier Version 1 -> creates immutable Version 4 without mutating v1..v3
        var restoreResp = await clientA.PostAsJsonAsync(
            $"/api/v1/reconstructions/{v1.VersionId}/restore",
            new RestoreVersionRequest(ExpectedLatestVersionNumber: 3, Notes: "Revert to auto v1"));
        Assert.Equal(HttpStatusCode.OK, restoreResp.StatusCode);
        var v4 = (await restoreResp.Content.ReadFromJsonAsync<ReconstructionVersionDetailDto>(JsonOptions))!;
        Assert.Equal(4, v4.VersionNumber);
        Assert.Equal(p1.X, v4.Placements.Single(x => x.FragmentId == p1.FragmentId).X);

        // Ownership checks (403)
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.PostAsJsonAsync($"/api/v1/reconstructions/{v1.VersionId}/manual-save",
            new SaveManualReconstructionRequest(editInputs))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.PostAsJsonAsync($"/api/v1/reconstructions/{v1.VersionId}/restore",
            new RestoreVersionRequest())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.GetAsync($"/api/v1/reconstructions/{v1.VersionId}/compare/{v2.VersionId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.PostAsJsonAsync($"/api/v1/reconstructions/{v2.VersionId}/fragments/{p1.FragmentId}/review",
            new MarkPlacementReviewedRequest())).StatusCode);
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
            return new AiDetectFragmentsResult("1.0.0", 240, 180, "dark", $"projects/{cmd.ProjectId}/overlay.png", list, 5.0);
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
