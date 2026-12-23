namespace PaperRebuild.Infrastructure.Options;

public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    public string Issuer { get; set; } = "PaperRebuild.Api";
    public string Audience { get; set; } = "PaperRebuild.Client";
    public string SigningKey { get; set; } = string.Empty;
    public int AccessTokenMinutes { get; set; } = 15;
    public int RefreshTokenDays { get; set; } = 7;
    public int PasswordResetTokenMinutes { get; set; } = 30;
}
