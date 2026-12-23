using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PaperRebuild.Application.Abstractions;

namespace PaperRebuild.Infrastructure.Auth;

public sealed class DevLogEmailSender(
    IHostEnvironment environment,
    ILogger<DevLogEmailSender> logger) : IEmailSender
{
    public Task SendPasswordResetAsync(
        string email,
        string resetToken,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken)
    {
        if (environment.IsDevelopment())
        {
            logger.LogInformation(
                "[DEV EMAIL] Password reset requested for {Email}. ExpiresAt={ExpiresAt:O}. ResetToken={ResetToken}",
                email,
                expiresAt,
                resetToken);
        }
        else
        {
            logger.LogInformation(
                "Password reset notification queued for user account (ExpiresAt={ExpiresAt:O}).",
                expiresAt);
        }

        return Task.CompletedTask;
    }
}
