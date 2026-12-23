using System.Text.Json;
using FluentValidation;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.Common;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Entities;
using PaperRebuild.Domain.Exceptions;
using PaperRebuild.Infrastructure.Options;
using PaperRebuild.Infrastructure.Persistence;

namespace PaperRebuild.Infrastructure.Auth;

public sealed class AuthService(
    PaperRebuildDbContext dbContext,
    IPasswordHasher<User> passwordHasher,
    IJwtTokenService jwtTokenService,
    IEmailSender emailSender,
    ICorrelationIdAccessor correlationIdAccessor,
    IOptions<JwtOptions> jwtOptions,
    TimeProvider timeProvider,
    IValidator<RegisterRequest> registerValidator,
    IValidator<LoginRequest> loginValidator,
    IValidator<RefreshTokenRequest> refreshValidator,
    IValidator<LogoutRequest> logoutValidator,
    IValidator<ForgotPasswordRequest> forgotPasswordValidator,
    IValidator<ResetPasswordRequest> resetPasswordValidator,
    ILogger<AuthService> logger) : IAuthService
{
    public async Task<AuthResponse> RegisterAsync(
        RegisterRequest request,
        string? clientIp,
        CancellationToken cancellationToken)
    {
        await registerValidator.ValidateAndThrowDomainAsync(request, cancellationToken);

        var normalizedEmail = NormalizeEmail(request.Email);
        var exists = await dbContext.Users.AnyAsync(u => u.Email == normalizedEmail, cancellationToken);
        if (exists)
        {
            throw new ConflictException("An account with this email already exists.");
        }

        var now = timeProvider.GetUtcNow();
        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = normalizedEmail,
            DisplayName = string.IsNullOrWhiteSpace(request.DisplayName) ? null : request.DisplayName.Trim(),
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        };
        user.PasswordHash = passwordHasher.HashPassword(user, request.Password);

        dbContext.Users.Add(user);
        AddAuditEvent(user.Id, "user.registered", "user", user.Id, new { email = normalizedEmail });

        var authResponse = IssueTokenPair(user, clientIp, now);
        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Registered user {UserId}", user.Id);
        return authResponse;
    }

    public async Task<AuthResponse> LoginAsync(
        LoginRequest request,
        string? clientIp,
        CancellationToken cancellationToken)
    {
        await loginValidator.ValidateAndThrowDomainAsync(request, cancellationToken);

        var normalizedEmail = NormalizeEmail(request.Email);
        var user = await dbContext.Users.SingleOrDefaultAsync(u => u.Email == normalizedEmail, cancellationToken);
        if (user is null || !user.IsActive)
        {
            throw new UnauthorizedException("Invalid email or password.");
        }

        var verifyResult = passwordHasher.VerifyHashedPassword(user, user.PasswordHash, request.Password);
        if (verifyResult == PasswordVerificationResult.Failed)
        {
            AddAuditEvent(user.Id, "user.login_failed", "user", user.Id, new { reason = "invalid_password" });
            await dbContext.SaveChangesAsync(cancellationToken);
            throw new UnauthorizedException("Invalid email or password.");
        }

        var now = timeProvider.GetUtcNow();
        if (verifyResult == PasswordVerificationResult.SuccessRehashNeeded)
        {
            user.PasswordHash = passwordHasher.HashPassword(user, request.Password);
            user.UpdatedAt = now;
        }

        AddAuditEvent(user.Id, "user.logged_in", "user", user.Id, new { clientIp });
        var authResponse = IssueTokenPair(user, clientIp, now);
        await dbContext.SaveChangesAsync(cancellationToken);

        return authResponse;
    }

    public async Task<AuthResponse> RefreshAsync(
        RefreshTokenRequest request,
        string? clientIp,
        CancellationToken cancellationToken)
    {
        await refreshValidator.ValidateAndThrowDomainAsync(request, cancellationToken);

        var tokenHash = jwtTokenService.HashToken(request.RefreshToken);
        var storedToken = await dbContext.RefreshTokens
            .Include(rt => rt.User)
            .SingleOrDefaultAsync(rt => rt.TokenHash == tokenHash, cancellationToken);

        if (storedToken is null)
        {
            throw new UnauthorizedException("Invalid refresh token.");
        }

        var now = timeProvider.GetUtcNow();

        if (storedToken.RevokedAt is not null || storedToken.ReplacedByTokenId is not null)
        {
            await RevokeAllUserTokensAsync(storedToken.UserId, now, cancellationToken);
            AddAuditEvent(storedToken.UserId, "auth.refresh_token_reuse_detected", "refresh_token", storedToken.Id, new { clientIp });
            await dbContext.SaveChangesAsync(cancellationToken);

            logger.LogWarning("Refresh token reuse detected for user {UserId}; all sessions revoked.", storedToken.UserId);
            throw new UnauthorizedException("Refresh token reuse detected. All sessions have been revoked.");
        }

        if (storedToken.ExpiresAt <= now)
        {
            storedToken.RevokedAt = now;
            await dbContext.SaveChangesAsync(cancellationToken);
            throw new UnauthorizedException("Refresh token has expired.");
        }

        if (!storedToken.User.IsActive)
        {
            throw new UnauthorizedException("User account is inactive.");
        }

        var authResponse = IssueTokenPair(storedToken.User, clientIp, now, out var newTokenEntity);
        storedToken.RevokedAt = now;
        storedToken.ReplacedByTokenId = newTokenEntity.Id;

        await dbContext.SaveChangesAsync(cancellationToken);
        return authResponse;
    }

    public async Task LogoutAsync(LogoutRequest request, CancellationToken cancellationToken)
    {
        await logoutValidator.ValidateAndThrowDomainAsync(request, cancellationToken);

        var tokenHash = jwtTokenService.HashToken(request.RefreshToken);
        var storedToken = await dbContext.RefreshTokens
            .SingleOrDefaultAsync(rt => rt.TokenHash == tokenHash, cancellationToken);

        if (storedToken is null)
        {
            return;
        }

        if (storedToken.RevokedAt is null)
        {
            storedToken.RevokedAt = timeProvider.GetUtcNow();
            AddAuditEvent(storedToken.UserId, "user.logged_out", "refresh_token", storedToken.Id, new { });
            await dbContext.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task<MessageResponse> ForgotPasswordAsync(
        ForgotPasswordRequest request,
        CancellationToken cancellationToken)
    {
        await forgotPasswordValidator.ValidateAndThrowDomainAsync(request, cancellationToken);

        var normalizedEmail = NormalizeEmail(request.Email);
        var user = await dbContext.Users
            .SingleOrDefaultAsync(u => u.Email == normalizedEmail && u.IsActive, cancellationToken);

        if (user is not null)
        {
            var now = timeProvider.GetUtcNow();
            var unusedTokens = await dbContext.PasswordResetTokens
                .Where(t => t.UserId == user.Id && t.UsedAt == null && t.ExpiresAt > now)
                .ToListAsync(cancellationToken);

            foreach (var oldToken in unusedTokens)
            {
                oldToken.UsedAt = now;
            }

            var rawResetToken = jwtTokenService.CreateOpaqueToken();
            var expiresAt = now.AddMinutes(jwtOptions.Value.PasswordResetTokenMinutes);

            dbContext.PasswordResetTokens.Add(new PasswordResetToken
            {
                Id = Guid.NewGuid(),
                UserId = user.Id,
                TokenHash = jwtTokenService.HashToken(rawResetToken),
                ExpiresAt = expiresAt,
                CreatedAt = now
            });

            AddAuditEvent(user.Id, "auth.password_reset_requested", "user", user.Id, new { });
            await dbContext.SaveChangesAsync(cancellationToken);
            await emailSender.SendPasswordResetAsync(user.Email, rawResetToken, expiresAt, cancellationToken);
        }

        return new MessageResponse("If an account with that email exists, password reset instructions have been processed.");
    }

    public async Task<MessageResponse> ResetPasswordAsync(
        ResetPasswordRequest request,
        CancellationToken cancellationToken)
    {
        await resetPasswordValidator.ValidateAndThrowDomainAsync(request, cancellationToken);

        var tokenHash = jwtTokenService.HashToken(request.Token);
        var now = timeProvider.GetUtcNow();

        var resetToken = await dbContext.PasswordResetTokens
            .Include(t => t.User)
            .SingleOrDefaultAsync(t => t.TokenHash == tokenHash, cancellationToken);

        if (resetToken is null || resetToken.UsedAt is not null || resetToken.ExpiresAt <= now || !resetToken.User.IsActive)
        {
            throw new DomainValidationException("Invalid or expired password reset token.");
        }

        resetToken.UsedAt = now;
        resetToken.User.PasswordHash = passwordHasher.HashPassword(resetToken.User, request.NewPassword);
        resetToken.User.UpdatedAt = now;

        await RevokeAllUserTokensAsync(resetToken.UserId, now, cancellationToken);
        AddAuditEvent(resetToken.UserId, "auth.password_reset_completed", "user", resetToken.UserId, new { });
        await dbContext.SaveChangesAsync(cancellationToken);

        return new MessageResponse("Password has been reset successfully.");
    }

    private AuthResponse IssueTokenPair(User user, string? clientIp, DateTimeOffset now)
        => IssueTokenPair(user, clientIp, now, out _);

    private AuthResponse IssueTokenPair(
        User user,
        string? clientIp,
        DateTimeOffset now,
        out RefreshToken refreshTokenEntity)
    {
        var (accessToken, accessExpiresAt) = jwtTokenService.CreateAccessToken(user);
        var rawRefreshToken = jwtTokenService.CreateOpaqueToken();
        var refreshExpiresAt = now.AddDays(jwtOptions.Value.RefreshTokenDays);

        refreshTokenEntity = new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = jwtTokenService.HashToken(rawRefreshToken),
            ExpiresAt = refreshExpiresAt,
            CreatedByIp = clientIp,
            CreatedAt = now
        };

        dbContext.RefreshTokens.Add(refreshTokenEntity);

        var userDto = new UserDto(
            user.Id,
            user.Email,
            user.DisplayName,
            user.IsActive,
            user.CreatedAt,
            user.UpdatedAt,
            user.PlatformRole);

        return new AuthResponse(
            accessToken,
            rawRefreshToken,
            accessExpiresAt,
            refreshExpiresAt,
            userDto);
    }

    private async Task RevokeAllUserTokensAsync(Guid userId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var activeTokens = await dbContext.RefreshTokens
            .Where(rt => rt.UserId == userId && rt.RevokedAt == null)
            .ToListAsync(cancellationToken);

        foreach (var token in activeTokens)
        {
            token.RevokedAt = now;
        }
    }

    private void AddAuditEvent(Guid userId, string action, string entityType, Guid entityId, object metadata)
    {
        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            MetadataJson = JsonSerializer.Serialize(metadata),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = timeProvider.GetUtcNow()
        });
    }

    private static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();
}
