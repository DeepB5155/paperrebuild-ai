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

public sealed class FragmentSegmentationIntegrationTests : IAsyncLifetime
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
        _testBucket = $"paperrebuild-seg-test-{Guid.NewGuid():N}";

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
                services.AddScoped<IAiSegmentationClient, DeterministicStubSegmentationClient>();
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
    public async Task Detect_EditPolygon_Split_Merge_Confirm_And_Ownership_Flow()
    {
        using var clientA = _factory.CreateClient();
        using var clientB = _factory.CreateClient();

        await RegisterAndAuthAsync(clientA, "seg-a@example.local");
        await RegisterAndAuthAsync(clientB, "seg-b@example.local");

        var projectResp = await clientA.PostAsJsonAsync("/api/v1/projects", new CreateProjectRequest(
            Name: "Combined Shreds",
            InputMode: InputMode.Mixed,
            OutputMode: OutputMode.Both,
            PageMode: PageMode.Single,
            CutType: CutType.Mixed,
            InitialPageCount: 1));
        projectResp.EnsureSuccessStatusCode();
        var project = (await projectResp.Content.ReadFromJsonAsync<ProjectDetailDto>(JsonOptions))!;
        var pages = await clientA.GetFromJsonAsync<List<DocumentPageDto>>($"/api/v1/projects/{project.Id}/pages", JsonOptions);
        var page = Assert.Single(pages!);

        var combinedPng = CreatePngBytes(200, 120, 77);
        var originalSha = Convert.ToHexStringLower(SHA256.HashData(combinedPng));

        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(combinedPng);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse("image/png");
        form.Add(content, "files", "combined_sheet.png");
        form.Add(new StringContent("Combined"), "uploadType");
        form.Add(new StringContent(page.Id.ToString()), "pageId");

        var uploadResp = await clientA.PostAsync($"/api/v1/projects/{project.Id}/uploads", form);
        Assert.Equal(HttpStatusCode.Created, uploadResp.StatusCode);
        var batch = (await uploadResp.Content.ReadFromJsonAsync<BatchUploadResponse>(JsonOptions))!;
        var upload = Assert.Single(batch.Uploaded);

        // 1. Run detection on page
        var detectResp = await clientA.PostAsJsonAsync($"/api/v1/pages/{page.Id}/detect", new DetectFragmentsRequest());
        Assert.Equal(HttpStatusCode.OK, detectResp.StatusCode);
        var detected = (await detectResp.Content.ReadFromJsonAsync<DetectFragmentsResponse>(JsonOptions))!;
        Assert.Equal(2, detected.TotalDetected);
        Assert.Equal(["P01-F0001", "P01-F0002"], detected.Fragments.Select(f => f.FragmentCode).ToArray());

        // Verify cutout PNG, mask PNG, and overlay preview stream 200
        var f1 = detected.Fragments[0];
        var f2 = detected.Fragments[1];
        Assert.Equal(HttpStatusCode.OK, (await clientA.GetAsync($"/api/v1/fragments/{f1.Id}/image")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await clientA.GetAsync($"/api/v1/fragments/{f1.Id}/mask")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await clientA.GetAsync($"/api/v1/uploads/{upload.Id}/segmentation-preview")).StatusCode);

        // 2. Manual boundary polygon update
        var editedPoly = new List<IReadOnlyList<double>>
        {
            new double[] { 12, 12 }, new double[] { 85, 12 }, new double[] { 85, 92 }, new double[] { 12, 92 }
        };
        var patchResp = await clientA.PatchAsJsonAsync($"/api/v1/fragments/{f1.Id}", new UpdateFragmentRequest(
            EdgeType: EdgeType.Straight,
            Polygon: editedPoly));
        Assert.Equal(HttpStatusCode.OK, patchResp.StatusCode);
        var patched = (await patchResp.Content.ReadFromJsonAsync<FragmentDetailDto>(JsonOptions))!;
        Assert.Equal(FragmentDetectionStatus.Corrected, patched.DetectionStatus);
        Assert.Equal(EdgeType.Straight, patched.EdgeType);
        Assert.Equal("manual_boundary_edit", patched.Lineage?.Operation);

        // 3. Cut-line split into P01-F0003 & P01-F0004
        var splitResp = await clientA.PostAsJsonAsync($"/api/v1/fragments/{f2.Id}/split", new SplitFragmentRequest(
            CutStart: [145, 5],
            CutEnd: [145, 110]));
        Assert.Equal(HttpStatusCode.OK, splitResp.StatusCode);
        var splitChildren = (await splitResp.Content.ReadFromJsonAsync<List<FragmentDetailDto>>(JsonOptions))!;
        Assert.Equal(2, splitChildren.Count);
        Assert.Equal(["P01-F0003", "P01-F0004"], splitChildren.Select(c => c.FragmentCode).ToArray());
        Assert.Equal(HttpStatusCode.NotFound, (await clientA.GetAsync($"/api/v1/fragments/{f2.Id}")).StatusCode);

        // 4. Merge split children back into P01-F0005
        var mergeResp = await clientA.PostAsJsonAsync($"/api/v1/pages/{page.Id}/fragments/merge", new MergeFragmentsRequest(
            splitChildren.Select(c => c.Id).ToList()));
        Assert.Equal(HttpStatusCode.OK, mergeResp.StatusCode);
        var merged = (await mergeResp.Content.ReadFromJsonAsync<FragmentDetailDto>(JsonOptions))!;
        Assert.Equal("P01-F0005", merged.FragmentCode);
        Assert.Equal("manual_merge", merged.Lineage?.Operation);

        // 5. List active fragments (P01-F0001 + P01-F0005) & confirm page
        var list = await clientA.GetFromJsonAsync<PagedResult<FragmentDetailDto>>($"/api/v1/pages/{page.Id}/fragments", JsonOptions);
        Assert.NotNull(list);
        Assert.Equal(2, list.TotalCount);

        var confirmResp = await clientA.PostAsync($"/api/v1/pages/{page.Id}/fragments/confirm", null);
        Assert.Equal(HttpStatusCode.OK, confirmResp.StatusCode);
        var confirm = (await confirmResp.Content.ReadFromJsonAsync<ConfirmFragmentsResponse>(JsonOptions))!;
        Assert.Equal(2, confirm.ConfirmedCount);
        Assert.Equal(PageStatus.Ready, confirm.PageStatus);

        // Original photo bytes & hash remain untouched
        var origBytes = await (await clientA.GetAsync($"/api/v1/uploads/{upload.Id}/content?workingCopy=false")).Content.ReadAsByteArrayAsync();
        Assert.Equal(originalSha, Convert.ToHexStringLower(SHA256.HashData(origBytes)));

        // Cross-user ownership checks (403)
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.PostAsJsonAsync($"/api/v1/pages/{page.Id}/detect", new DetectFragmentsRequest())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.GetAsync($"/api/v1/fragments/{merged.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.GetAsync($"/api/v1/fragments/{merged.Id}/mask")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.PatchAsJsonAsync($"/api/v1/fragments/{merged.Id}", new UpdateFragmentRequest(EdgeType: EdgeType.Mixed))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.DeleteAsync($"/api/v1/fragments/{merged.Id}")).StatusCode);

        // Delete one fragment cleanly
        Assert.Equal(HttpStatusCode.NoContent, (await clientA.DeleteAsync($"/api/v1/fragments/{merged.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientA.GetAsync($"/api/v1/fragments/{merged.Id}")).StatusCode);
    }

    private sealed class DeterministicStubSegmentationClient(IObjectStorageService storage) : IAiSegmentationClient
    {
        private async Task<AiStoredFragmentArtifact> CreateArtifactAsync(
            Guid projectId, Guid pageId, string workingKey, int index, int x, int y, int w, int h, string edgeType, CancellationToken ct)
        {
            await using var src = await storage.GetObjectAsync(workingKey, ct);
            using var ms = new MemoryStream();
            await src.CopyToAsync(ms, ct);
            var bytes = ms.ToArray();

            var artifactId = Guid.NewGuid().ToString("N");
            var imgKey = $"projects/{projectId}/pages/{pageId}/fragments/{artifactId}/cutout.png";
            var maskKey = $"projects/{projectId}/pages/{pageId}/fragments/{artifactId}/mask.png";
            await storage.PutObjectAsync(imgKey, new MemoryStream(bytes), "image/png", ct);
            await storage.PutObjectAsync(maskKey, new MemoryStream(bytes), "image/png", ct);

            IReadOnlyList<IReadOnlyList<double>> srcPoly =
            [
                [x, y], [x + w, y], [x + w, y + h], [x, y + h]
            ];
            IReadOnlyList<IReadOnlyList<double>> localPoly =
            [
                [0, 0], [w, 0], [w, h], [0, h]
            ];

            return new AiStoredFragmentArtifact(
                artifactId,
                imgKey,
                maskKey,
                new AiFragmentMetadataPayload(
                    index,
                    new FragmentBoundingBoxDto(x, y, w, h),
                    srcPoly,
                    localPoly,
                    [[1, 0, -x], [0, 1, -y], [0, 0, 1]],
                    [[1, 0, x], [0, 1, y], [0, 0, 1]],
                    w,
                    h,
                    w * h,
                    2 * (w + h),
                    edgeType,
                    0.0,
                    88.5,
                    false,
                    false));
        }

        public async Task<AiDetectFragmentsResult> DetectAsync(AiDetectFragmentsCommand cmd, CancellationToken ct)
        {
            var f1 = await CreateArtifactAsync(cmd.ProjectId, cmd.PageId, cmd.WorkingStorageKey, 1, 10, 10, 75, 80, "straight", ct);
            var f2 = await CreateArtifactAsync(cmd.ProjectId, cmd.PageId, cmd.WorkingStorageKey, 2, 110, 10, 80, 95, "irregular", ct);

            var overlayKey = $"projects/{cmd.ProjectId}/uploads/{cmd.UploadId}/segmentation/overlay.png";
            await using var src = await storage.GetObjectAsync(cmd.WorkingStorageKey, ct);
            using var ms = new MemoryStream();
            await src.CopyToAsync(ms, ct);
            await storage.PutObjectAsync(overlayKey, new MemoryStream(ms.ToArray()), "image/png", ct);

            return new AiDetectFragmentsResult("1.0.0", 200, 120, "dark_matte", overlayKey, [f1, f2], 12.0);
        }

        public Task<AiStoredFragmentArtifact> ExtractPolygonAsync(AiExtractPolygonCommand cmd, CancellationToken ct) =>
            CreateArtifactAsync(cmd.ProjectId, cmd.PageId, cmd.WorkingStorageKey, 1, 12, 12, 73, 80, "straight", ct);

        public async Task<IReadOnlyList<AiStoredFragmentArtifact>> SplitAsync(AiSplitFragmentCommand cmd, CancellationToken ct)
        {
            var left = await CreateArtifactAsync(cmd.ProjectId, cmd.PageId, cmd.WorkingStorageKey, 1, 110, 10, 34, 95, "mixed", ct);
            var right = await CreateArtifactAsync(cmd.ProjectId, cmd.PageId, cmd.WorkingStorageKey, 2, 146, 10, 44, 95, "mixed", ct);
            return [left, right];
        }

        public Task<AiStoredFragmentArtifact> MergeAsync(AiMergeFragmentsCommand cmd, CancellationToken ct) =>
            CreateArtifactAsync(cmd.ProjectId, cmd.PageId, cmd.WorkingStorageKey, 1, 110, 10, 80, 95, "irregular", ct);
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
