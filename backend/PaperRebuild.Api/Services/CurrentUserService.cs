using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Domain.Exceptions;

namespace PaperRebuild.Api.Services;

public sealed class CurrentUserService(IHttpContextAccessor httpContextAccessor) : ICurrentUserService
{
    public Guid? UserId
    {
        get
        {
            var user = httpContextAccessor.HttpContext?.User;
            if (user?.Identity?.IsAuthenticated != true)
            {
                return null;
            }

            var rawId = user.FindFirstValue(ClaimTypes.NameIdentifier)
                ?? user.FindFirstValue(JwtRegisteredClaimNames.Sub);

            return Guid.TryParse(rawId, out var parsed) ? parsed : null;
        }
    }

    public string? Email =>
        httpContextAccessor.HttpContext?.User.FindFirstValue(ClaimTypes.Email)
        ?? httpContextAccessor.HttpContext?.User.FindFirstValue(JwtRegisteredClaimNames.Email);

    public bool IsAuthenticated => UserId.HasValue;

    public Guid GetRequiredUserId() =>
        UserId ?? throw new UnauthorizedException("Authenticated user context is required.");
}
