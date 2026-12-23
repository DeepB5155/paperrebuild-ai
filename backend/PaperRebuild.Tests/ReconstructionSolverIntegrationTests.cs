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

public sealed class ReconstructionSolverIntegrationTests : IAsyncLifetime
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
        _testBucket = $"paperrebuild-recon-test-{Guid.NewGuid():N}";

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
                services.AddScoped<IAiSegmentationClient, StubFiveFragSegClient>();
                services.RemoveAll<IAiFeatureClient>();
                services.AddScoped<IAiFeatureClient, StubFeatureClient>();
                services.RemoveAll<IAiMatchingClient>();
                services.AddScoped<IAiMatchingClient, StubMatchingClient>();
                services.RemoveAll<IAiReconstructionClient>();
                services.AddScoped<IAiReconstructionClient, StubGlobalSolverClient>();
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
    public async Task SolvePage_PersistsImmutableVersions_RespectsLockedAnchors_AppliesAlternatives_And_EnforcesOwnership()
    {
        using var clientA = _factory.CreateClient();
        using var clientB = _factory.CreateClient();

        await RegisterAndAuthAsync(clientA, "recon-a@example.local");
        await RegisterAndAuthAsync(clientB, "recon-b@example.local");

        var projectResp = await clientA.PostAsJsonAsync("/api/v1/projects", new CreateProjectRequest(
            Name: "Global Reconstruction Project",
            InputMode: InputMode.Combined,
            OutputMode: OutputMode.Both,
            PageMode: PageMode.Single,
            CutType: CutType.Irregular,
            InitialPageCount: 1,
            DefaultPageSize: "A4"));
        projectResp.EnsureSuccessStatusCode();
        var project = (await projectResp.Content.ReadFromJsonAsync<ProjectDetailDto>(JsonOptions))!;
        var page = Assert.Single((await clientA.GetFromJsonAsync<List<DocumentPageDto>>($"/api/v1/projects/{project.Id}/pages", JsonOptions))!);

        var pngBytes = CreatePngBytes(300, 200, 96);
        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(pngBytes);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse("image/png");
        form.Add(content, "files", "five_fragments.png");
        form.Add(new StringContent("Combined"), "uploadType");
        form.Add(new StringContent(page.Id.ToString()), "pageId");

        var upResp = await clientA.PostAsync($"/api/v1/projects/{project.Id}/uploads", form);
        Assert.Equal(HttpStatusCode.Created, upResp.StatusCode);

        var detResp = await clientA.PostAsJsonAsync($"/api/v1/pages/{page.Id}/detect", new DetectFragmentsRequest());
        Assert.Equal(HttpStatusCode.OK, detResp.StatusCode);
        var fragPage = (await clientA.GetFromJsonAsync<PagedResult<FragmentDetailDto>>($"/api/v1/pages/{page.Id}/fragments", JsonOptions))!;
        var fragments = fragPage.Items;
        Assert.Equal(5, fragments.Count);

        // Version 1: Direct /reconstruct auto-runs features + pairwise matching + global solve
        var v1Resp = await clientA.PostAsJsonAsync($"/api/v1/pages/{page.Id}/reconstruct", new RunGlobalSolveRequest(
            IdempotencyKey: "recon-v1"));
        Assert.Equal(HttpStatusCode.OK, v1Resp.StatusCode);
        var v1 = (await v1Resp.Content.ReadFromJsonAsync<ReconstructionVersionDetailDto>(JsonOptions))!;
        Assert.Equal(1, v1.VersionNumber);
        Assert.Equal(4, v1.Diagnostics.PlacedCount);
        Assert.Equal(1, v1.Diagnostics.UnplacedCount);
        Assert.Equal(1, v1.Diagnostics.CycleContradictions);
        Assert.Equal(2, v1.Alternatives.Count);

        // Idempotency replay returns same VersionId
        var replayResp = await clientA.PostAsJsonAsync($"/api/v1/pages/{page.Id}/reconstruct", new RunGlobalSolveRequest(
            IdempotencyKey: "recon-v1"));
        Assert.Equal(HttpStatusCode.OK, replayResp.StatusCode);
        var replay = (await replayResp.Content.ReadFromJsonAsync<ReconstructionVersionDetailDto>(JsonOptions))!;
        Assert.Equal(v1.VersionId, replay.VersionId);

        // Version 2: Pin fragment[0] as a locked manual anchor at custom coordinates
        var pinnedFrag = fragments[0];
        var v2Resp = await clientA.PostAsJsonAsync($"/api/v1/pages/{page.Id}/reconstruct", new RunGlobalSolveRequest(
            LockedAnchors: [new LockedPlacementAnchorRequest(pinnedFrag.Id, 610.0, 420.0, 12.5, 1.0, true)]));
        Assert.Equal(HttpStatusCode.OK, v2Resp.StatusCode);
        var v2 = (await v2Resp.Content.ReadFromJsonAsync<ReconstructionVersionDetailDto>(JsonOptions))!;
        Assert.Equal(2, v2.VersionNumber);
        Assert.NotEqual(v1.VersionId, v2.VersionId);
        var pinnedPlaced = v2.Placements.Single(p => p.FragmentId == pinnedFrag.Id);
        Assert.True(pinnedPlaced.IsLocked);
        Assert.Equal("manual", pinnedPlaced.PlacementSource);
        Assert.Equal(610.0, pinnedPlaced.X);
        Assert.Equal(420.0, pinnedPlaced.Y);
        Assert.Equal(12.5, pinnedPlaced.Rotation);

        // Version 3: Apply alternative layout #1 from immutable Version 1 without altering v1
        var v3Resp = await clientA.PostAsJsonAsync($"/api/v1/reconstructions/{v1.VersionId}/apply-alternative",
            new ApplyAlternativeLayoutRequest(LayoutIndex: 1, Notes: "Try alternate layout"));
        Assert.Equal(HttpStatusCode.OK, v3Resp.StatusCode);
        var v3 = (await v3Resp.Content.ReadFromJsonAsync<ReconstructionVersionDetailDto>(JsonOptions))!;
        Assert.Equal(3, v3.VersionNumber);
        Assert.Equal(v1.Alternatives[1].PlacedCount, v3.Placements.Count);

        var versions = await clientA.GetFromJsonAsync<List<ReconstructionVersionSummaryDto>>(
            $"/api/v1/pages/{page.Id}/reconstructions", JsonOptions);
        Assert.Equal(3, versions!.Count);

        // Ownership checks (403 Forbidden for User B)
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.PostAsJsonAsync($"/api/v1/pages/{page.Id}/reconstruct", new RunGlobalSolveRequest())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.GetAsync($"/api/v1/pages/{page.Id}/reconstructions")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.GetAsync($"/api/v1/reconstructions/{v1.VersionId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.PostAsJsonAsync($"/api/v1/reconstructions/{v1.VersionId}/apply-alternative",
            new ApplyAlternativeLayoutRequest(0))).StatusCode);
    }

    private sealed class StubFiveFragSegClient(IObjectStorageService storage) : IAiSegmentationClient
    {
        public async Task<AiDetectFragmentsResult> DetectAsync(AiDetectFragmentsCommand cmd, CancellationToken ct)
        {
            await using var src = await storage.GetObjectAsync(cmd.WorkingStorageKey, ct);
            using var ms = new MemoryStream();
            await src.CopyToAsync(ms, ct);
            var bytes = ms.ToArray();

            var list = new List<AiStoredFragmentArtifact>();
            for (var i = 1; i <= 5; i++)
            {
                var aid = Guid.NewGuid().ToString("N");
                var imgKey = $"projects/{cmd.ProjectId}/pages/{cmd.PageId}/fragments/{aid}/cutout.png";
                var maskKey = $"projects/{cmd.ProjectId}/pages/{cmd.PageId}/fragments/{aid}/mask.png";
                await storage.PutObjectAsync(imgKey, new MemoryStream(bytes), "image/png", ct);
                await storage.PutObjectAsync(maskKey, new MemoryStream(bytes), "image/png", ct);

                list.Add(new AiStoredFragmentArtifact(aid, imgKey, maskKey, new AiFragmentMetadataPayload(
                    i, new FragmentBoundingBoxDto((i - 1) * 10, 0, 100, 100),
                    [[0, 0], [100, 0], [100, 100], [0, 100]], [[0, 0], [100, 0], [100, 100], [0, 100]],
                    [[1, 0, 0], [0, 1, 0], [0, 0, 1]], [[1, 0, 0], [0, 1, 0], [0, 0, 1]],
                    100, 100, 10000, 400, "irregular", 0.0, 90.0, false, false)));
            }

            return new AiDetectFragmentsResult(
                "1.0.0", 300, 200, "dark_matte", $"projects/{cmd.ProjectId}/uploads/{cmd.UploadId}/segmentation/overlay.png",
                list, 15.0);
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
            var geom = new GeometryFeaturesDto(
                10000, 400, 100, 100, 1.0, [50, 50], [0, 0, 100, 100], 10000, 0.99, 0.0, 4,
                [[0, 0], [100, 0], [100, 100], [0, 100]], 40, 0.01, 0.01, 4);
            var seg = new BoundaryEdgeSegmentDto(0, [100, 0], [100, 100], 100, 90, 0.05, 0.02, 0.1, "irregular", 0.9, new double[16], [230, 228, 224], 5.0);
            var edges = new EdgeFeaturesDto("irregular", 0.5, 0.5, 4, [seg]);
            var visual = new VisualFeaturesDto(new double[24], [85, 0, 2], [4, 1, 1], [[230, 228, 224]], new double[8], new double[8], 12.0, 1.1, 5, [0.25, 0.25, 0.25, 0.25], 0, 0, 0, 0.05, 0.1, 0.0, [], []);
            var ocr = new OcrResultDto(false, "disabled", "latin", "", 0, 0, 0, [], "disabled", "Disabled", null);
            var quality = new FeatureQualityIndicatorsDto(0.9, [], 0.99, true, false);
            return new AiExtractFeaturesResult(dbgKey, new AiFragmentFeatureReport(
                cmd.FragmentId.ToString(), cmd.FragmentCode, "1.0.0", new string('b', 64), geom, edges, visual, ocr, quality, 8.0));
        }
    }

    private sealed class StubMatchingClient : IAiMatchingClient
    {
        public Task<AiRunMatchingResult> RunMatchingAsync(AiRunMatchingCommand command, CancellationToken ct)
        {
            var f0 = command.Fragments[0];
            var f1 = command.Fragments[1];
            var cand = new AiCandidateMatchItem(
                f0.FragmentId, f1.FragmentId, f0.FragmentCode, f1.FragmentCode, 1, "irregular", "irregular", 0.88,
                new ScoreBreakdownDto(0.9, 0.9, 0.85, null, 0.85, ["geometry", "edge", "visual", "color"], ["ocr"],
                    new Dictionary<string, double> { ["geometry"] = 0.3 }, "Experimental", 0.88, "high", ["matched"]),
                new PairwiseTransformDto(0, 2, 0.0, [100.0, 0.0], 1.0, [100.0, 50.0], [0.0, 50.0], 100.0, 0.0));
            return Task.FromResult(new AiRunMatchingResult("1.0.0", command.Fragments.Count, 1, 0, [cand], 5.0));
        }
    }

    private sealed class StubGlobalSolverClient : IAiReconstructionClient
    {
        public Task<AiGlobalSolveResult> SolveLayoutAsync(AiSolveLayoutCommand command, CancellationToken ct)
        {
            var anchored = command.LockedAnchors.ToDictionary(a => a.FragmentId);
            var placements = new List<AiPlacedFragmentPoseResult>();
            for (var i = 0; i < 4; i++)
            {
                var node = command.Fragments[i];
                var isLocked = anchored.TryGetValue(node.FragmentId, out var a);
                placements.Add(new AiPlacedFragmentPoseResult(
                    node.FragmentId,
                    node.FragmentCode,
                    isLocked ? a!.X : 24.0 + i * 100.0,
                    isLocked ? a!.Y : 24.0,
                    isLocked ? a!.Rotation : 0.0,
                    isLocked ? a!.Scale : 1.0,
                    isLocked ? 1.0 : 0.88,
                    isLocked,
                    isLocked,
                    isLocked ? "manual" : "automatic",
                    "C01",
                    false,
                    []));
            }

            var unplacedNode = command.Fragments[4];
            var unplaced = new List<AiUnplacedFragmentResult>
            {
                new(unplacedNode.FragmentId, unplacedNode.FragmentCode, "no_viable_candidates", null, [])
            };
            var bounds = new CanvasBoundsDto(0, 0, 2480, 3508, 2480, 3508, true, 2480, 3508, false);
            var contradiction = new ContradictionDto(
                "cycle_closure_mismatch", "warning", [command.Fragments[0].FragmentId, command.Fragments[3].FragmentId],
                ["m-contested"], 34.0, 12.0, null, "ignored_conflicting_cycle_edge", "Simulated cycle contradiction");
            var alt = new AiAlternativeLayoutResult(
                1, 3, 2, 0.72, 0, "Alternative branch", placements.Take(3).ToList(),
                [.. unplaced, new(command.Fragments[3].FragmentId, command.Fragments[3].FragmentCode, "excluded_contested_join", 0.55, [])],
                bounds);
            var primary = new AiAlternativeLayoutResult(0, 4, 1, 0.81, 1, "Primary solve", placements, unplaced, bounds);
            var diag = new SolverDiagnosticsDto(5, 1, 0, 0, 4, 1, 1, 1, 0, anchored.Count, 0.81, 0.5, true, ["unplaced_fragments:1"]);
            var comps = new List<ConnectedComponentDto>
            {
                new("C01", placements.Select(p => p.FragmentId).ToList(), [], 0.88, [24, 24, 424, 124])
            };

            return Task.FromResult(new AiGlobalSolveResult("1.0.0", placements, unplaced, comps, [contradiction], [primary, alt], bounds, diag, 4.2));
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
