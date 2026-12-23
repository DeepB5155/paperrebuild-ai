namespace PaperRebuild.Infrastructure.Options;

public sealed class AiServiceOptions
{
    public const string SectionName = "AiService";

    public string BaseUrl { get; set; } = "http://localhost:8000";
    public int TimeoutSeconds { get; set; } = 3;
    public int MaxFragmentsPerJob { get; set; } = 2000;
}
