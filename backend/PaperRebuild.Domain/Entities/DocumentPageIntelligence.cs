namespace PaperRebuild.Domain.Entities;

public sealed class DocumentPageIntelligence
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid PageId { get; set; }
    public Guid? VersionId { get; set; }
    public string AlgorithmVersion { get; set; } = string.Empty;
    public string Category { get; set; } = "archival_general";
    public double CategoryConfidence { get; set; }
    public bool IsCategoryAdvisory { get; set; } = true;
    public string CategoryKeywordsJson { get; set; } = "[]";
    public string CategoryExplanation { get; set; } = string.Empty;
    public string TablesJson { get; set; } = "[]";
    public string FullPageText { get; set; } = string.Empty;
    public string OriginalPixelsNote { get; set; } = string.Empty;
    public double ProcessingMs { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public Project Project { get; set; } = null!;
    public DocumentPage Page { get; set; } = null!;
    public ReconstructionVersion? Version { get; set; }
    public ICollection<DocumentTextRegion> TextRegions { get; set; } = new List<DocumentTextRegion>();
}
