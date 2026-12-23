using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.Common;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Enums;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.PixelFormats;

namespace PaperRebuild.Tests;

public sealed class UploadIntegrationTests : IAsyncLifetime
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
        _testBucket = $"paperrebuild-test-{Guid.NewGuid():N}";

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
            builder.UseSetting("Uploads:MaxTotalPixels", "20000000");
        });
    }

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        await CleanupBucketAsync();
        _s3Client.Dispose();
        await _testDb.DisposeAsync();
    }

    [Fact]
    public async Task Formats_ChecksumPreservation_ExifWorkingCopy_Duplicates_InvalidFiles_And_Ownership()
    {
        using var clientA = _factory.CreateClient();
        using var clientB = _factory.CreateClient();

        await RegisterAndAuthAsync(clientA, "uploadA@example.local");
        await RegisterAndAuthAsync(clientB, "uploadB@example.local");

        var project = await CreateProjectAsync(clientA, "Mixed Upload Test", InputMode.Mixed);
        var pages = await clientA.GetFromJsonAsync<List<DocumentPageDto>>($"/api/v1/projects/{project.Id}/pages", JsonOptions);
        var pageId = pages![0].Id;

        // 1. Valid PNG, JPEG, WebP, TIFF uploads + exact byte/SHA-256 preservation
        var pngBytes = CreatePngBytes(32, 24, 10);
        var jpgBytes = CreateJpegBytes(32, 24, exifOrientation: null);
        var webpBytes = CreateWebpBytes(32, 24);
        var tiffBytes = CreateTiffBytes(32, 24);

        using var batchContent = new MultipartFormDataContent();
        AddFile(batchContent, pngBytes, "frag1.png", "image/png");
        AddFile(batchContent, jpgBytes, "frag2.jpg", "image/jpeg");
        AddFile(batchContent, webpBytes, "frag3.webp", "image/webp");
        AddFile(batchContent, tiffBytes, "frag4.tiff", "image/tiff");
        batchContent.Add(new StringContent("Individual"), "uploadType");
        batchContent.Add(new StringContent(pageId.ToString()), "pageId");

        var batchResp = await clientA.PostAsync($"/api/v1/projects/{project.Id}/uploads", batchContent);
        Assert.Equal(HttpStatusCode.Created, batchResp.StatusCode);
        var batchResult = await batchResp.Content.ReadFromJsonAsync<BatchUploadResponse>(JsonOptions);
        Assert.NotNull(batchResult);
        Assert.Equal(4, batchResult.TotalSucceeded);
        Assert.Equal(0, batchResult.TotalRejected);

        // Verify stored PNG original bytes match untouched original bytes & checksum
        var pngDto = batchResult.Uploaded.Single(u => u.OriginalFilename == "frag1.png");
        var storedOrigResp = await clientA.GetAsync($"/api/v1/uploads/{pngDto.Id}/content?workingCopy=false");
        Assert.Equal(HttpStatusCode.OK, storedOrigResp.StatusCode);
        var storedOrigBytes = await storedOrigResp.Content.ReadAsByteArrayAsync();
        Assert.Equal(pngBytes, storedOrigBytes);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(pngBytes)), pngDto.Sha256Hash);

        // 2. EXIF Orientation=6 JPEG: original stays untouched; working copy is auto-oriented (24x40)
        var exifJpgBytes = CreateJpegBytes(40, 24, exifOrientation: 6);
        using var exifForm = new MultipartFormDataContent();
        AddFile(exifForm, exifJpgBytes, "rotated.jpg", "image/jpeg");
        exifForm.Add(new StringContent("Combined"), "uploadType");
        exifForm.Add(new StringContent("idem-exif-001"), "idempotencyKey");

        var exifResp = await clientA.PostAsync($"/api/v1/projects/{project.Id}/uploads", exifForm);
        Assert.Equal(HttpStatusCode.Created, exifResp.StatusCode);
        var exifBatch = await exifResp.Content.ReadFromJsonAsync<BatchUploadResponse>(JsonOptions);
        var exifDto = exifBatch!.Uploaded[0];
        Assert.Equal(6, exifDto.ExifOrientation);
        Assert.True(exifDto.HasWorkingCopy);
        Assert.Equal(24, exifDto.Width);
        Assert.Equal(40, exifDto.Height);

        var origExifDownload = await (await clientA.GetAsync($"/api/v1/uploads/{exifDto.Id}/content?workingCopy=false")).Content.ReadAsByteArrayAsync();
        Assert.Equal(exifJpgBytes, origExifDownload);

        // 3. Idempotency replay returns same upload without duplication
        using var replayForm = new MultipartFormDataContent();
        AddFile(replayForm, exifJpgBytes, "rotated.jpg", "image/jpeg");
        replayForm.Add(new StringContent("Combined"), "uploadType");
        replayForm.Add(new StringContent("idem-exif-001"), "idempotencyKey");
        var replayResp = await clientA.PostAsync($"/api/v1/projects/{project.Id}/uploads", replayForm);
        Assert.Equal(HttpStatusCode.Created, replayResp.StatusCode);
        var replayBatch = await replayResp.Content.ReadFromJsonAsync<BatchUploadResponse>(JsonOptions);
        Assert.Equal(exifDto.Id, replayBatch!.Uploaded[0].Id);

        // 4. Duplicate SHA-256 without allowDuplicates -> 409 Conflict
        using var dupForm = new MultipartFormDataContent();
        AddFile(dupForm, pngBytes, "frag1_copy.png", "image/png");
        var dupResp = await clientA.PostAsync($"/api/v1/projects/{project.Id}/uploads", dupForm);
        Assert.Equal(HttpStatusCode.Conflict, dupResp.StatusCode);

        // 5. Invalid/disguised files rejected with 400
        using var fakeForm = new MultipartFormDataContent();
        AddFile(fakeForm, Encoding.UTF8.GetBytes("MZ-not-a-real-png"), "malware.png", "image/png");
        Assert.Equal(HttpStatusCode.BadRequest, (await clientA.PostAsync($"/api/v1/projects/{project.Id}/uploads", fakeForm)).StatusCode);

        using var mismatchForm = new MultipartFormDataContent();
        AddFile(mismatchForm, pngBytes, "actually_png.jpg", "image/jpeg");
        Assert.Equal(HttpStatusCode.BadRequest, (await clientA.PostAsync($"/api/v1/projects/{project.Id}/uploads", mismatchForm)).StatusCode);

        // 6. Signed URL works against MinIO directly
        var signed = await clientA.GetFromJsonAsync<SignedUrlResponse>($"/api/v1/uploads/{pngDto.Id}/signed-url", JsonOptions);
        Assert.NotNull(signed);
        using var rawHttp = new HttpClient();
        var minioDirect = await rawHttp.GetAsync(signed.Url);
        Assert.Equal(HttpStatusCode.OK, minioDirect.StatusCode);
        Assert.Equal(pngBytes, await minioDirect.Content.ReadAsByteArrayAsync());

        // 7. Versioned replace & soft delete
        var replacementBytes = CreatePngBytes(36, 36, 99);
        using var replaceForm = new MultipartFormDataContent();
        var replaceContent = new ByteArrayContent(replacementBytes);
        replaceContent.Headers.ContentType = MediaTypeHeaderValue.Parse("image/png");
        replaceForm.Add(replaceContent, "file", "frag1_v2.png");
        var replaceResp = await clientA.PostAsync($"/api/v1/uploads/{pngDto.Id}/replace", replaceForm);
        Assert.Equal(HttpStatusCode.Created, replaceResp.StatusCode);
        var v2Dto = await replaceResp.Content.ReadFromJsonAsync<UploadDto>(JsonOptions);
        Assert.Equal(2, v2Dto!.VersionNumber);

        // 8. Cross-user ownership enforcement
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.GetAsync($"/api/v1/uploads/{v2Dto.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.GetAsync($"/api/v1/uploads/{v2Dto.Id}/signed-url")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.GetAsync($"/api/v1/uploads/{v2Dto.Id}/content")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.DeleteAsync($"/api/v1/uploads/{v2Dto.Id}")).StatusCode);

        // 9. Delete upload removes from active list
        Assert.Equal(HttpStatusCode.NoContent, (await clientA.DeleteAsync($"/api/v1/uploads/{v2Dto.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientA.GetAsync($"/api/v1/uploads/{v2Dto.Id}")).StatusCode);
    }

    [Fact]
    public async Task BatchOf105Files_UploadsReliably_And_AbandonedMultipartCleansUp()
    {
        using var client = _factory.CreateClient();
        await RegisterAndAuthAsync(client, "batch105@example.local");
        var project = await CreateProjectAsync(client, "105 Fragment Batch", InputMode.Individual);

        using var batchForm = new MultipartFormDataContent();
        for (var i = 0; i < 105; i++)
        {
            var bytes = CreatePngBytes(12, 12, seed: (byte)i);
            AddFile(batchForm, bytes, $"piece_{i:D3}.png", "image/png");
        }
        batchForm.Add(new StringContent("Individual"), "uploadType");

        var resp = await client.PostAsync($"/api/v1/projects/{project.Id}/uploads", batchForm);
        Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
        var batch = await resp.Content.ReadFromJsonAsync<BatchUploadResponse>(JsonOptions);
        Assert.NotNull(batch);
        Assert.Equal(105, batch.TotalSucceeded);
        Assert.Equal(0, batch.TotalRejected);

        var page1 = await client.GetFromJsonAsync<PagedResult<UploadDto>>($"/api/v1/projects/{project.Id}/uploads?page=1&pageSize=50", JsonOptions);
        Assert.Equal(105, page1!.TotalCount);
        Assert.Equal(50, page1.Items.Count);

        // Initiate an abandoned multipart upload and verify cleanup runs cleanly
        await _s3Client.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest
        {
            BucketName = _testBucket,
            Key = $"projects/{project.Id}/abandoned/test.png"
        });

        using var scope = _factory.Services.CreateScope();
        var storage = scope.ServiceProvider.GetRequiredService<IObjectStorageService>();
        var aborted = await storage.CleanupAbandonedMultipartUploadsAsync(TimeSpan.Zero, CancellationToken.None);
        Assert.True(aborted >= 1);
    }

    private async Task CleanupBucketAsync()
    {
        try
        {
            var list = await _s3Client.ListObjectsV2Async(new ListObjectsV2Request { BucketName = _testBucket });
            if (list.S3Objects is { Count: > 0 })
            {
                await _s3Client.DeleteObjectsAsync(new DeleteObjectsRequest
                {
                    BucketName = _testBucket,
                    Objects = list.S3Objects.Select(o => new KeyVersion { Key = o.Key }).ToList()
                });
            }
            await _s3Client.DeleteBucketAsync(_testBucket);
        }
        catch
        {
            // Ignore cleanup issues on teardown.
        }
    }

    private static async Task RegisterAndAuthAsync(HttpClient client, string email)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(email, "Password123", email));
        resp.EnsureSuccessStatusCode();
        var auth = await resp.Content.ReadFromJsonAsync<AuthResponse>(JsonOptions);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth!.AccessToken);
    }

    private static async Task<ProjectDetailDto> CreateProjectAsync(HttpClient client, string name, InputMode inputMode)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/projects", new CreateProjectRequest(
            Name: name,
            InputMode: inputMode,
            OutputMode: OutputMode.Both,
            PageMode: PageMode.Multiple,
            CutType: CutType.Mixed,
            InitialPageCount: 2));
        resp.EnsureSuccessStatusCode();
        return (await resp.Content.ReadFromJsonAsync<ProjectDetailDto>(JsonOptions))!;
    }

    private static void AddFile(MultipartFormDataContent form, byte[] bytes, string fileName, string contentType)
    {
        var fileContent = new ByteArrayContent(bytes);
        fileContent.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        form.Add(fileContent, "files", fileName);
    }

    private static byte[] CreatePngBytes(int width, int height, byte seed)
    {
        using var img = new Image<Rgba32>(width, height, new Rgba32(seed, (byte)(seed * 2), (byte)(255 - seed), 255));
        img[0, 0] = new Rgba32(seed, 10, 20, 255);
        using var ms = new MemoryStream();
        img.SaveAsPng(ms);
        return ms.ToArray();
    }

    private static byte[] CreateJpegBytes(int width, int height, ushort? exifOrientation)
    {
        using var img = new Image<Rgba32>(width, height, new Rgba32(220, 210, 190, 255));
        if (exifOrientation.HasValue)
        {
            var profile = new ExifProfile();
            profile.SetValue(ExifTag.Orientation, exifOrientation.Value);
            img.Metadata.ExifProfile = profile;
        }
        using var ms = new MemoryStream();
        img.SaveAsJpeg(ms);
        return ms.ToArray();
    }

    private static byte[] CreateWebpBytes(int width, int height)
    {
        using var img = new Image<Rgba32>(width, height, new Rgba32(180, 200, 210, 255));
        using var ms = new MemoryStream();
        img.SaveAsWebp(ms);
        return ms.ToArray();
    }

    private static byte[] CreateTiffBytes(int width, int height)
    {
        using var img = new Image<Rgba32>(width, height, new Rgba32(200, 190, 180, 255));
        using var ms = new MemoryStream();
        img.SaveAsTiff(ms);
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

        throw new InvalidOperationException(".env file not found for MinIO integration test.");
    }
}
