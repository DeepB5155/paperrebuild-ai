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
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.Common;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Enums;
using PaperRebuild.Infrastructure.Persistence;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace PaperRebuild.Tests;

public sealed class Phase20CommercialIntegrationTests : IAsyncLifetime
{
    private const string TestSigningKey = "integration-test-jwt-signing-key-with-at-least-64-characters-12345";
    private const string TestWebhookSecret = "whsec_integration_test_secret_123456";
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
        _testBucket = $"paperrebuild-p20-test-{Guid.NewGuid():N}";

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
            builder.UseSetting("Billing:WebhookSecret", TestWebhookSecret);
            builder.UseSetting("RateLimiting:AuthPermitLimit", "200");
            builder.UseSetting("Storage:Endpoint", _minioEndpoint);
            builder.UseSetting("Storage:PublicEndpoint", _minioEndpoint);
            builder.UseSetting("Storage:Bucket", _testBucket);
            builder.UseSetting("Storage:AccessKey", _minioUser);
            builder.UseSetting("Storage:SecretKey", _minioPass);
            builder.UseSetting("Storage:UseSsl", "false");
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
    public async Task Billing_Webhooks_Reconciliation_Teams_Admin_ApiKeys_And_Compliance_Work()
    {
        using var ownerClient = _factory.CreateClient();
        using var memberClient = _factory.CreateClient();
        using var outsiderClient = _factory.CreateClient();
        using var adminClient = _factory.CreateClient();

        var ownerAuth = await RegisterAndAuthAsync(ownerClient, "p20-owner@example.local");
        var memberAuth = await RegisterAndAuthAsync(memberClient, "p20-member@example.local");
        await RegisterAndAuthAsync(outsiderClient, "p20-outsider@example.local");
        var adminAuth = await RegisterAndAuthAsync(adminClient, "p20-admin@example.local");

        // Promote admin user in DB and login again to obtain Admin role claim
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PaperRebuildDbContext>();
            var adminUser = await db.Users.SingleAsync(u => u.Id == adminAuth.User.Id);
            adminUser.PlatformRole = "Admin";
            await db.SaveChangesAsync();
        }
        var loginResp = await adminClient.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest("p20-admin@example.local", "Password123"));
        loginResp.EnsureSuccessStatusCode();
        var refreshedAdmin = (await loginResp.Content.ReadFromJsonAsync<AuthResponse>(JsonOptions))!;
        adminClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", refreshedAdmin.AccessToken);

        // 1. Billing checkout + tampered webhook rejection + verified HMAC webhook + idempotent replay + reconciliation
        var dashBefore = (await ownerClient.GetFromJsonAsync<BillingDashboardDto>("/api/v1/billing/dashboard", JsonOptions))!;
        Assert.Equal("free", dashBefore.Subscription.PlanCode);
        Assert.False(dashBefore.Subscription.Entitlements.SearchablePdfEnabled);

        var checkoutResp = await ownerClient.PostAsJsonAsync("/api/v1/billing/checkout", new CreateCheckoutRequest("pro"));
        Assert.Equal(HttpStatusCode.Created, checkoutResp.StatusCode);
        var checkout = (await checkoutResp.Content.ReadFromJsonAsync<CheckoutSessionDto>(JsonOptions))!;
        Assert.Equal(2900, checkout.AmountCents);

        var webhookBody = JsonSerializer.Serialize(new
        {
            eventId = "evt_p20_1001",
            eventType = "invoice.paid",
            checkoutId = checkout.CheckoutId,
            providerInvoiceId = "in_live_1001",
            providerSubscriptionId = "sub_live_1001",
            planCode = "pro"
        });

        // Tampered signature rejected
        using var badHook = new HttpRequestMessage(HttpMethod.Post, "/api/v1/billing/webhook")
        {
            Content = new StringContent(webhookBody, Encoding.UTF8, "application/json")
        };
        badHook.Headers.Add("X-Billing-Signature", "t=1700000000,v1=deadbeef");
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().SendAsync(badHook)).StatusCode);

        // Valid signed webhook reconciles invoice & upgrades subscription
        var validSig = SignWebhook(webhookBody, TestWebhookSecret, DateTimeOffset.UtcNow);
        using var goodHook = new HttpRequestMessage(HttpMethod.Post, "/api/v1/billing/webhook")
        {
            Content = new StringContent(webhookBody, Encoding.UTF8, "application/json")
        };
        goodHook.Headers.Add("X-Billing-Signature", validSig);
        var hookResp = await _factory.CreateClient().SendAsync(goodHook);
        Assert.Equal(HttpStatusCode.OK, hookResp.StatusCode);
        var receipt1 = (await hookResp.Content.ReadFromJsonAsync<BillingWebhookReceiptDto>(JsonOptions))!;
        Assert.True(receipt1.SignatureVerified);
        Assert.False(receipt1.DuplicateIgnored);
        Assert.Equal("pro", receipt1.UpdatedPlanCode);

        // Replay same eventId -> ignored idempotently
        using var replayHook = new HttpRequestMessage(HttpMethod.Post, "/api/v1/billing/webhook")
        {
            Content = new StringContent(webhookBody, Encoding.UTF8, "application/json")
        };
        replayHook.Headers.Add("X-Billing-Signature", validSig);
        var replayReceipt = (await (await _factory.CreateClient().SendAsync(replayHook))
            .Content.ReadFromJsonAsync<BillingWebhookReceiptDto>(JsonOptions))!;
        Assert.True(replayReceipt.DuplicateIgnored);

        var dashAfter = (await ownerClient.GetFromJsonAsync<BillingDashboardDto>("/api/v1/billing/dashboard", JsonOptions))!;
        Assert.Equal("pro", dashAfter.Subscription.PlanCode);
        Assert.True(dashAfter.Subscription.Entitlements.SearchablePdfEnabled);
        Assert.Contains(dashAfter.Invoices, i => i.Status == "paid" && i.ReconciledByWebhookEventId == "evt_p20_1001");

        var recon = (await ownerClient.GetFromJsonAsync<BillingReconciliationReportDto>("/api/v1/billing/reconciliation", JsonOptions))!;
        Assert.True(recon.IsBalanced);
        Assert.Equal(0, recon.UnreconciledPaidInvoices);

        // 2. Team workspaces, invitations, role permissions, project sharing & review assignments
        var wsResp = await ownerClient.PostAsJsonAsync("/api/v1/teams", new CreateWorkspaceRequest("Archival Team"));
        Assert.Equal(HttpStatusCode.Created, wsResp.StatusCode);
        var ws = (await wsResp.Content.ReadFromJsonAsync<TeamWorkspaceDto>(JsonOptions))!;

        var invResp = await ownerClient.PostAsJsonAsync($"/api/v1/teams/{ws.Id}/invitations",
            new InviteTeamMemberRequest("p20-member@example.local", "Viewer"));
        Assert.Equal(HttpStatusCode.Created, invResp.StatusCode);
        var invite = (await invResp.Content.ReadFromJsonAsync<TeamInvitationDto>(JsonOptions))!;
        Assert.False(string.IsNullOrWhiteSpace(invite.DevInviteToken));

        // Outsider cannot accept member's invitation token
        Assert.Equal(HttpStatusCode.Forbidden, (await outsiderClient.PostAsJsonAsync(
            "/api/v1/teams/invitations/accept", new AcceptInvitationRequest(invite.DevInviteToken!))).StatusCode);

        // Member accepts as Viewer
        Assert.Equal(HttpStatusCode.OK, (await memberClient.PostAsJsonAsync(
            "/api/v1/teams/invitations/accept", new AcceptInvitationRequest(invite.DevInviteToken!))).StatusCode);

        var projResp = await ownerClient.PostAsJsonAsync("/api/v1/projects", new CreateProjectRequest(
            Name: "Shared Historical Ledger",
            InputMode: InputMode.Combined,
            OutputMode: OutputMode.Both,
            PageMode: PageMode.Single,
            CutType: CutType.Straight,
            InitialPageCount: 1));
        projResp.EnsureSuccessStatusCode();
        var project = (await projResp.Content.ReadFromJsonAsync<ProjectDetailDto>(JsonOptions))!;

        // Share project with workspace
        var shareResp = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{project.Id}/shares",
            new ShareProjectRequest(ws.Id, "Viewer"));
        Assert.Equal(HttpStatusCode.Created, shareResp.StatusCode);

        // Viewer can list/view shared project, but CANNOT modify or create review assignments (403)
        var memberProjects = (await memberClient.GetFromJsonAsync<PagedResult<ProjectDetailDto>>("/api/v1/projects", JsonOptions))!;
        Assert.Contains(memberProjects.Items, p => p.Id == project.Id);
        Assert.Equal(HttpStatusCode.OK, (await memberClient.GetAsync($"/api/v1/projects/{project.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await memberClient.PostAsJsonAsync(
            $"/api/v1/projects/{project.Id}/reviews",
            new CreateReviewAssignmentRequest(memberAuth.User.Id, null, "Check seams"))).StatusCode);

        // Promote member to Reviewer -> can create/update review, still CANNOT delete owner's project (403)
        Assert.Equal(HttpStatusCode.OK, (await ownerClient.PatchAsJsonAsync(
            $"/api/v1/teams/{ws.Id}/members/{memberAuth.User.Id}/role",
            new UpdateMemberRoleRequest("Reviewer"))).StatusCode);

        var revResp = await ownerClient.PostAsJsonAsync($"/api/v1/projects/{project.Id}/reviews",
            new CreateReviewAssignmentRequest(memberAuth.User.Id, null, "Verify invoice column alignment"));
        Assert.Equal(HttpStatusCode.Created, revResp.StatusCode);
        var rev = (await revResp.Content.ReadFromJsonAsync<ReviewAssignmentDto>(JsonOptions))!;

        var updRevResp = await memberClient.PatchAsJsonAsync(
            $"/api/v1/projects/{project.Id}/reviews/{rev.Id}",
            new UpdateReviewStatusRequest("Approved", "Looks accurate"));
        Assert.Equal(HttpStatusCode.OK, updRevResp.StatusCode);
        var updatedRev = (await updRevResp.Content.ReadFromJsonAsync<ReviewAssignmentDto>(JsonOptions))!;
        Assert.Equal("Approved", updatedRev.Status);

        Assert.Equal(HttpStatusCode.Forbidden, (await memberClient.DeleteAsync($"/api/v1/projects/{project.Id}")).StatusCode);

        // 3. External API keys, rate limiting & developer docs
        Assert.Equal(HttpStatusCode.OK, (await _factory.CreateClient().GetAsync("/api/v1/developer/docs")).StatusCode);
        var keyResp = await ownerClient.PostAsJsonAsync("/api/v1/api-keys",
            new CreateApiKeyRequest("Research Script", ["projects:read"], RateLimitPerMinute: 5));
        Assert.Equal(HttpStatusCode.Created, keyResp.StatusCode);
        var createdKey = (await keyResp.Content.ReadFromJsonAsync<CreateApiKeyResponse>(JsonOptions))!;

        using var apiKeyClient = _factory.CreateClient();
        apiKeyClient.DefaultRequestHeaders.Add("X-API-Key", createdKey.PlaintextSecretKey);
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await apiKeyClient.GetAsync("/api/v1/projects")).StatusCode);
        }
        // 6th call inside 1 minute triggers 429 rate limit
        Assert.Equal(HttpStatusCode.TooManyRequests, (await apiKeyClient.GetAsync("/api/v1/projects")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await ownerClient.DeleteAsync($"/api/v1/api-keys/{createdKey.ApiKey.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await apiKeyClient.GetAsync("/api/v1/projects")).StatusCode);

        // 4. Admin portal, abuse report, suspension & audit trail
        Assert.Equal(HttpStatusCode.Forbidden, (await ownerClient.GetAsync("/api/v1/admin/overview")).StatusCode);
        var overview = (await adminClient.GetFromJsonAsync<AdminOverviewDto>("/api/v1/admin/overview", JsonOptions))!;
        Assert.True(overview.TotalUsers >= 4);
        Assert.True(overview.ActivePaidSubscriptions >= 1);

        var abuseResp = await ownerClient.PostAsJsonAsync("/api/v1/abuse-reports",
            new CreateAbuseReportRequest(memberAuth.User.Id, null, "quota_abuse", "Automated scraping detected"));
        Assert.Equal(HttpStatusCode.Created, abuseResp.StatusCode);
        var abuse = (await abuseResp.Content.ReadFromJsonAsync<AbuseReportDto>(JsonOptions))!;

        var resAbuseResp = await adminClient.PatchAsJsonAsync($"/api/v1/admin/abuse-reports/{abuse.Id}",
            new ResolveAbuseReportRequest("Resolved", "Suspended offending user", SuspendTargetUser: true));
        Assert.Equal(HttpStatusCode.OK, resAbuseResp.StatusCode);

        // Suspended member can no longer login
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().PostAsJsonAsync(
            "/api/v1/auth/login", new LoginRequest("p20-member@example.local", "Password123"))).StatusCode);

        var adminLogs = (await adminClient.GetFromJsonAsync<List<AuditLogEntryDto>>("/api/v1/admin/audit-logs?limit=50", JsonOptions))!;
        Assert.Contains(adminLogs, a => a.Action == "admin.abuse_report_resolved");

        // 5. Compliance: upload file -> data export -> account deletion removes MinIO object & user
        using (var form = new MultipartFormDataContent())
        {
            var content = new ByteArrayContent(CreatePngBytes(120, 90, 150));
            content.Headers.ContentType = MediaTypeHeaderValue.Parse("image/png");
            form.Add(content, "files", "compliance_doc.png");
            form.Add(new StringContent("Combined"), "uploadType");
            Assert.Equal(HttpStatusCode.Created, (await ownerClient.PostAsync($"/api/v1/projects/{project.Id}/uploads", form)).StatusCode);
        }

        var exportData = (await ownerClient.GetFromJsonAsync<ComplianceDataExportDto>("/api/v1/compliance/data-export", JsonOptions))!;
        Assert.Equal(ownerAuth.User.Email, exportData.Profile.Email);
        Assert.Contains(exportData.Projects, p => p.Id == project.Id);

        // Wrong email rejected before deletion
        Assert.Equal(HttpStatusCode.BadRequest, (await ownerClient.PostAsJsonAsync(
            "/api/v1/compliance/delete-account", new DeleteAccountRequest("wrong@example.local", "Password123"))).StatusCode);

        var delResp = await ownerClient.PostAsJsonAsync("/api/v1/compliance/delete-account",
            new DeleteAccountRequest(ownerAuth.User.Email, "Password123"));
        Assert.Equal(HttpStatusCode.OK, delResp.StatusCode);
        var receipt = (await delResp.Content.ReadFromJsonAsync<AccountDeletionReceiptDto>(JsonOptions))!;
        Assert.Equal(1, receipt.DeletedProjectsCount);
        Assert.True(receipt.DeletedStorageObjectsCount >= 1);

        var s3After = await _s3Client.ListObjectsV2Async(new ListObjectsV2Request
        {
            BucketName = _testBucket,
            Prefix = $"projects/{project.Id}/"
        });
        Assert.Empty(s3After.S3Objects ?? []);

        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().PostAsJsonAsync(
            "/api/v1/auth/login", new LoginRequest(ownerAuth.User.Email, "Password123"))).StatusCode);
    }

    private static string SignWebhook(string rawBody, string secret, DateTimeOffset ts)
    {
        var unix = ts.ToUnixTimeSeconds();
        var signed = $"{unix}.{rawBody}";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var hex = Convert.ToHexStringLower(hmac.ComputeHash(Encoding.UTF8.GetBytes(signed)));
        return $"t={unix},v1={hex}";
    }

    private static async Task<AuthResponse> RegisterAndAuthAsync(HttpClient client, string email)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(email, "Password123", email));
        resp.EnsureSuccessStatusCode();
        var auth = (await resp.Content.ReadFromJsonAsync<AuthResponse>(JsonOptions))!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return auth;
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
