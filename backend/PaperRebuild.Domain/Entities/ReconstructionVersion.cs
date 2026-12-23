namespace PaperRebuild.Domain.Entities;

public sealed class ReconstructionVersion
{
    public Guid Id { get; set; }
    public Guid JobId { get; set; }
    public int VersionNumber { get; set; }
    public string? OriginalOutputStorageKey { get; set; }
    public string? EnhancedOutputStorageKey { get; set; }
    public string MetadataJson { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? CreatedByUserId { get; set; }

    public ReconstructionJob Job { get; set; } = null!;
    public User? CreatedByUser { get; set; }
    public ICollection<FragmentPlacement> Placements { get; set; } = new List<FragmentPlacement>();
    public ICollection<ExportedFile> ExportedFiles { get; set; } = new List<ExportedFile>();
}
