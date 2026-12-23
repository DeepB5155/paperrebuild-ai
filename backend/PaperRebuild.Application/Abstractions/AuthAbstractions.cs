using PaperRebuild.Application.DTOs;

namespace PaperRebuild.Application.Abstractions;

public interface ICurrentUserService
{
    Guid? UserId { get; }
    string? Email { get; }
    bool IsAuthenticated { get; }
    Guid GetRequiredUserId();
}

public interface IEmailSender
{
    Task SendPasswordResetAsync(
        string email,
        string resetToken,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken);
}

public interface IAuthService
{
    Task<AuthResponse> RegisterAsync(RegisterRequest request, string? clientIp, CancellationToken cancellationToken);
    Task<AuthResponse> LoginAsync(LoginRequest request, string? clientIp, CancellationToken cancellationToken);
    Task<AuthResponse> RefreshAsync(RefreshTokenRequest request, string? clientIp, CancellationToken cancellationToken);
    Task LogoutAsync(LogoutRequest request, CancellationToken cancellationToken);
    Task<MessageResponse> ForgotPasswordAsync(ForgotPasswordRequest request, CancellationToken cancellationToken);
    Task<MessageResponse> ResetPasswordAsync(ResetPasswordRequest request, CancellationToken cancellationToken);
}

public interface IUserProfileService
{
    Task<UserDto> GetProfileAsync(Guid userId, CancellationToken cancellationToken);
    Task<UserDto> UpdateProfileAsync(Guid userId, UpdateProfileRequest request, CancellationToken cancellationToken);
}

public interface IResourceOwnershipService
{
    Task EnsureProjectOwnerAsync(Guid projectId, Guid userId, CancellationToken cancellationToken);
    Task EnsureStrictProjectOwnerAsync(Guid projectId, Guid userId, CancellationToken cancellationToken);
    Task EnsureProjectReadAccessAsync(Guid projectId, Guid userId, CancellationToken cancellationToken);
    Task EnsurePageOwnerAsync(Guid pageId, Guid userId, CancellationToken cancellationToken);
    Task EnsureUploadOwnerAsync(Guid uploadId, Guid userId, CancellationToken cancellationToken);
    Task EnsureFragmentOwnerAsync(Guid fragmentId, Guid userId, CancellationToken cancellationToken);
    Task EnsureJobOwnerAsync(Guid jobId, Guid userId, CancellationToken cancellationToken);
    Task EnsureMatchOwnerAsync(Guid matchId, Guid userId, CancellationToken cancellationToken);
    Task EnsureVersionOwnerAsync(Guid versionId, Guid userId, CancellationToken cancellationToken);
    Task EnsureExportOwnerAsync(Guid exportId, Guid userId, CancellationToken cancellationToken);
}
