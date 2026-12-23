namespace PaperRebuild.Infrastructure.Options;

public sealed class UploadOptions
{
    public const string SectionName = "Uploads";

    public long MaxFileSizeBytes { get; set; } = 50L * 1024 * 1024;
    public int MaxBatchFileCount { get; set; } = 200;
    public int MaxProjectFileCount { get; set; } = 1000;
    public int MaxImageWidth { get; set; } = 20_000;
    public int MaxImageHeight { get; set; } = 20_000;
    public long MaxTotalPixels { get; set; } = 100_000_000;
    public int SignedUrlExpirySeconds { get; set; } = 300;
    public int AbandonedMultipartAgeHours { get; set; } = 24;
}
