using PaperRebuild.Domain.Enums;

namespace PaperRebuild.Domain.Entities;

public sealed class ExportedFile
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid VersionId { get; set; }
    public Guid? JobId { get; set; }
    public ExportFormat Format { get; set; }
    public ExportOutputType OutputType { get; set; } = ExportOutputType.Original;
    public JobStatus Status { get; set; } = JobStatus.Completed;
    public string StorageKey { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = "application/octet-stream";
    public long FileSizeBytes { get; set; }
    public string? Sha256Hash { get; set; }
    public string SettingsJson { get; set; } = "{}";
    public string? ErrorMessage { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public Project Project { get; set; } = null!;
    public ReconstructionVersion Version { get; set; } = null!;
    public ReconstructionJob? Job { get; set; }
}
