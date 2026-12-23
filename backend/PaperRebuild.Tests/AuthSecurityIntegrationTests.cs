using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Entities;
using PaperRebuild.Domain.Enums;
using PaperRebuild.Domain.Exceptions;

namespace PaperRebuild.Tests;

public sealed class AuthSecurityIntegrationTests : IAsyncLifetime
{
    private const string TestSigningKey = "integration-test-jwt-signing-key-with-at-least-64-characters-12345";
    private readonly PostgresTestDatabase _testDb = new();
    private readonly CapturingEmailSender _emailSender = new();
    private WebApplicationFactory<Program> _factory = null!;

    public async Task InitializeAsync()
    {
        await _testDb.InitializeAsync();
        _factory = CreateFactory(authPermitLimit: 100);
    }

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        await _testDb.DisposeAsync();
    }

    private WebApplicationFactory<Program> CreateFactory(int authPermitLimit)
    {
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:Default", _testDb.ConnectionString);
            builder.UseSetting("Jwt:Issuer", "PaperRebuild.Api");
            builder.UseSetting("Jwt:Audience", "PaperRebuild.Client");
            builder.UseSetting("Jwt:SigningKey", TestSigningKey);
            builder.UseSetting("Jwt:AccessTokenMinutes", "15");
            builder.UseSetting("Jwt:RefreshTokenDays", "7");
            builder.UseSetting("RateLimiting:AuthPermitLimit", authPermitLimit.ToString());
            builder.UseSetting("RateLimiting:AuthWindowSeconds", "60");

            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IEmailSender>();
                services.AddSingleton<IEmailSender>(_emailSender);
            });
        });
    }

    [Fact]
    public async Task Register_Login_ProfileUpdate_And_DuplicateRejected()
    {
        using var client = _factory.CreateClient();

        // Unauthenticated profile access is rejected
        var unauthResp = await client.GetAsync("/api/v1/users/me");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthResp.StatusCode);

        // Register with mixed-case email + whitespace -> normalized
        var regResp = await client.PostAsJsonAsync("/api/v1/auth/register",
            new RegisterRequest("  Alice.Test@Example.Local ", "Password123", "Alice"));
        Assert.Equal(HttpStatusCode.Created, regResp.StatusCode);
        var auth = await regResp.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotNull(auth);
        Assert.Equal("alice.test@example.local", auth.User.Email);

        // Duplicate registration with normalized email returns 409 Conflict
        var dupResp = await client.PostAsJsonAsync("/api/v1/auth/register",
            new RegisterRequest("ALICE.TEST@example.local", "Password123", "Alice2"));
        Assert.Equal(HttpStatusCode.Conflict, dupResp.StatusCode);

        // Read and update profile with access token
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        var meResp = await client.GetAsync("/api/v1/users/me");
        Assert.Equal(HttpStatusCode.OK, meResp.StatusCode);

        var patchResp = await client.PatchAsJsonAsync("/api/v1/users/me", new UpdateProfileRequest("Alice Updated"));
        Assert.Equal(HttpStatusCode.OK, patchResp.StatusCode);
        var updated = await patchResp.Content.ReadFromJsonAsync<UserDto>();
        Assert.Equal("Alice Updated", updated?.DisplayName);

        // Wrong password returns 401
        var badLogin = await client.PostAsJsonAsync("/api/v1/auth/login",
            new LoginRequest("alice.test@example.local", "WrongPass123"));
        Assert.Equal(HttpStatusCode.Unauthorized, badLogin.StatusCode);
    }

    [Fact]
    public async Task ExpiredAndTamperedAccessTokens_AreRejected()
    {
        using var client = _factory.CreateClient();

        // Expired token signed with valid key
        var expiredToken = CreateJwtToken(Guid.NewGuid(), "expired@example.local", DateTime.UtcNow.AddMinutes(-5));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", expiredToken);
        var expiredResp = await client.GetAsync("/api/v1/users/me");
        Assert.Equal(HttpStatusCode.Unauthorized, expiredResp.StatusCode);

        // Tampered token signed with wrong key
        var tamperedToken = CreateJwtToken(Guid.NewGuid(), "tamper@example.local", DateTime.UtcNow.AddMinutes(10),
            signingKey: "wrong-signing-key-that-must-fail-signature-verification-00000");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tamperedToken);
        var tamperedResp = await client.GetAsync("/api/v1/users/me");
        Assert.Equal(HttpStatusCode.Unauthorized, tamperedResp.StatusCode);
    }

    [Fact]
    public async Task RefreshTokenRotation_DetectsReuse_AndRevokesAllSessions()
    {
        using var client = _factory.CreateClient();

        var regResp = await client.PostAsJsonAsync("/api/v1/auth/register",
            new RegisterRequest("rotate@example.local", "Password123"));
        var initial = await regResp.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotNull(initial);

        // Valid rotation succeeds
        var refreshResp = await client.PostAsJsonAsync("/api/v1/auth/refresh",
            new RefreshTokenRequest(initial.RefreshToken));
        Assert.Equal(HttpStatusCode.OK, refreshResp.StatusCode);
        var rotated = await refreshResp.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotNull(rotated);
        Assert.NotEqual(initial.RefreshToken, rotated.RefreshToken);

        // Reusing the old refresh token triggers reuse detection -> 401 AND revokes rotated token too
        var reuseResp = await client.PostAsJsonAsync("/api/v1/auth/refresh",
            new RefreshTokenRequest(initial.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, reuseResp.StatusCode);

        var postReuseResp = await client.PostAsJsonAsync("/api/v1/auth/refresh",
            new RefreshTokenRequest(rotated.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, postReuseResp.StatusCode);
    }

    [Fact]
    public async Task LogoutAndExpiredRefreshToken_AreRejected()
    {
        using var client = _factory.CreateClient();

        var regResp = await client.PostAsJsonAsync("/api/v1/auth/register",
            new RegisterRequest("logout@example.local", "Password123"));
        var auth = await regResp.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotNull(auth);

        // Logout revokes refresh token
        var logoutResp = await client.PostAsJsonAsync("/api/v1/auth/logout",
            new LogoutRequest(auth.RefreshToken));
        Assert.Equal(HttpStatusCode.NoContent, logoutResp.StatusCode);

        var afterLogoutRefresh = await client.PostAsJsonAsync("/api/v1/auth/refresh",
            new RefreshTokenRequest(auth.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, afterLogoutRefresh.StatusCode);

        // Force-expire another login token in DB -> rejected
        var loginResp = await client.PostAsJsonAsync("/api/v1/auth/login",
            new LoginRequest("logout@example.local", "Password123"));
        var secondAuth = await loginResp.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotNull(secondAuth);

        await using (var db = _testDb.CreateDbContext())
        {
            var tokens = await db.RefreshTokens
                .Where(t => t.UserId == secondAuth.User.Id && t.RevokedAt == null)
                .ToListAsync();
            foreach (var token in tokens)
            {
                token.ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1);
            }
            await db.SaveChangesAsync();
        }

        var expiredRefreshResp = await client.PostAsJsonAsync("/api/v1/auth/refresh",
            new RefreshTokenRequest(secondAuth.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, expiredRefreshResp.StatusCode);
    }

    [Fact]
    public async Task PasswordReset_IsSingleUse_AndRevokesExistingSessions()
    {
        using var client = _factory.CreateClient();

        var regResp = await client.PostAsJsonAsync("/api/v1/auth/register",
            new RegisterRequest("reset@example.local", "OldPass123"));
        var initial = await regResp.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotNull(initial);

        var forgotResp = await client.PostAsJsonAsync("/api/v1/auth/forgot-password",
            new ForgotPasswordRequest("reset@example.local"));
        Assert.Equal(HttpStatusCode.OK, forgotResp.StatusCode);

        var capturedToken = _emailSender.TokensByEmail["reset@example.local"];
        Assert.False(string.IsNullOrWhiteSpace(capturedToken));

        var resetResp = await client.PostAsJsonAsync("/api/v1/auth/reset-password",
            new ResetPasswordRequest(capturedToken, "NewPass456"));
        Assert.Equal(HttpStatusCode.OK, resetResp.StatusCode);

        // Same reset token cannot be reused
        var reuseReset = await client.PostAsJsonAsync("/api/v1/auth/reset-password",
            new ResetPasswordRequest(capturedToken, "Another789"));
        Assert.Equal(HttpStatusCode.BadRequest, reuseReset.StatusCode);

        // Prior refresh token was revoked during password reset
        var oldRefresh = await client.PostAsJsonAsync("/api/v1/auth/refresh",
            new RefreshTokenRequest(initial.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, oldRefresh.StatusCode);

        // Old password fails, new password succeeds
        var oldLogin = await client.PostAsJsonAsync("/api/v1/auth/login",
            new LoginRequest("reset@example.local", "OldPass123"));
        Assert.Equal(HttpStatusCode.Unauthorized, oldLogin.StatusCode);

        var newLogin = await client.PostAsJsonAsync("/api/v1/auth/login",
            new LoginRequest("reset@example.local", "NewPass456"));
        Assert.Equal(HttpStatusCode.OK, newLogin.StatusCode);
    }

    [Fact]
    public async Task AuthEndpoints_EnforceRateLimit_With429()
    {
        await using var limitedFactory = CreateFactory(authPermitLimit: 2);
        using var client = limitedFactory.CreateClient();

        var r1 = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest("a@b.local", "Password123"));
        var r2 = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest("a@b.local", "Password123"));
        var r3 = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest("a@b.local", "Password123"));

        Assert.Equal(HttpStatusCode.Unauthorized, r1.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, r2.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, r3.StatusCode);
    }

    [Fact]
    public async Task ResourceOwnershipService_DeniesCrossUserAccessByGuessedId()
    {
        using var client = _factory.CreateClient();

        var userAResp = await client.PostAsJsonAsync("/api/v1/auth/register",
            new RegisterRequest("usera@example.local", "Password123"));
        var userA = (await userAResp.Content.ReadFromJsonAsync<AuthResponse>())!.User;

        var userBResp = await client.PostAsJsonAsync("/api/v1/auth/register",
            new RegisterRequest("userb@example.local", "Password123"));
        var userB = (await userBResp.Content.ReadFromJsonAsync<AuthResponse>())!.User;

        var projectId = Guid.NewGuid();
        var pageId = Guid.NewGuid();
        var uploadId = Guid.NewGuid();
        var fragmentId = Guid.NewGuid();
        var jobId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        var exportId = Guid.NewGuid();

        await using (var db = _testDb.CreateDbContext())
        {
            db.Projects.Add(new Project { Id = projectId, UserId = userA.Id, Name = "Private A" });
            db.DocumentPages.Add(new DocumentPage { Id = pageId, ProjectId = projectId, PageNumber = 1 });
            db.Uploads.Add(new Upload
            {
                Id = uploadId,
                ProjectId = projectId,
                PageId = pageId,
                StorageKey = "private/u1.png",
                OriginalFilename = "u1.png",
                ContentType = "image/png",
                FileSize = 512,
                Sha256Hash = new string('b', 64),
                UploadType = UploadType.Individual
            });
            db.Fragments.Add(new Fragment
            {
                Id = fragmentId,
                PageId = pageId,
                UploadId = uploadId,
                FragmentCode = "P01-F0001",
                ImageStorageKey = "private/f1.png"
            });
            db.ReconstructionJobs.Add(new ReconstructionJob { Id = jobId, PageId = pageId });
            db.ReconstructionVersions.Add(new ReconstructionVersion { Id = versionId, JobId = jobId, VersionNumber = 1 });
            db.ExportedFiles.Add(new ExportedFile
            {
                Id = exportId,
                ProjectId = projectId,
                VersionId = versionId,
                Format = ExportFormat.Pdf,
                OutputType = ExportOutputType.Original,
                StorageKey = "private/export.pdf"
            });
            await db.SaveChangesAsync();
        }

        using var scope = _factory.Services.CreateScope();
        var ownership = scope.ServiceProvider.GetRequiredService<IResourceOwnershipService>();

        // Owner succeeds across the full hierarchy
        await ownership.EnsureProjectOwnerAsync(projectId, userA.Id, CancellationToken.None);
        await ownership.EnsurePageOwnerAsync(pageId, userA.Id, CancellationToken.None);
        await ownership.EnsureUploadOwnerAsync(uploadId, userA.Id, CancellationToken.None);
        await ownership.EnsureFragmentOwnerAsync(fragmentId, userA.Id, CancellationToken.None);
        await ownership.EnsureJobOwnerAsync(jobId, userA.Id, CancellationToken.None);
        await ownership.EnsureVersionOwnerAsync(versionId, userA.Id, CancellationToken.None);
        await ownership.EnsureExportOwnerAsync(exportId, userA.Id, CancellationToken.None);

        // User B guessing User A's IDs is denied with ForbiddenException
        await Assert.ThrowsAsync<ForbiddenException>(() => ownership.EnsureProjectOwnerAsync(projectId, userB.Id, CancellationToken.None));
        await Assert.ThrowsAsync<ForbiddenException>(() => ownership.EnsurePageOwnerAsync(pageId, userB.Id, CancellationToken.None));
        await Assert.ThrowsAsync<ForbiddenException>(() => ownership.EnsureUploadOwnerAsync(uploadId, userB.Id, CancellationToken.None));
        await Assert.ThrowsAsync<ForbiddenException>(() => ownership.EnsureFragmentOwnerAsync(fragmentId, userB.Id, CancellationToken.None));
        await Assert.ThrowsAsync<ForbiddenException>(() => ownership.EnsureJobOwnerAsync(jobId, userB.Id, CancellationToken.None));
        await Assert.ThrowsAsync<ForbiddenException>(() => ownership.EnsureVersionOwnerAsync(versionId, userB.Id, CancellationToken.None));
        await Assert.ThrowsAsync<ForbiddenException>(() => ownership.EnsureExportOwnerAsync(exportId, userB.Id, CancellationToken.None));

        // Non-existent ID returns NotFoundException
        await Assert.ThrowsAsync<NotFoundException>(() => ownership.EnsureProjectOwnerAsync(Guid.NewGuid(), userB.Id, CancellationToken.None));
    }

    private static string CreateJwtToken(Guid userId, string email, DateTime expiresUtc, string signingKey = TestSigningKey)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(
            issuer: "PaperRebuild.Api",
            audience: "PaperRebuild.Client",
            claims:
            [
                new Claim(JwtRegisteredClaimNames.Sub, userId.ToString()),
                new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
                new Claim(JwtRegisteredClaimNames.Email, email)
            ],
            notBefore: expiresUtc.AddMinutes(-15),
            expires: expiresUtc,
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private sealed class CapturingEmailSender : IEmailSender
    {
        public Dictionary<string, string> TokensByEmail { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task SendPasswordResetAsync(string email, string resetToken, DateTimeOffset expiresAt, CancellationToken cancellationToken)
        {
            TokensByEmail[email] = resetToken;
            return Task.CompletedTask;
        }
    }
}
