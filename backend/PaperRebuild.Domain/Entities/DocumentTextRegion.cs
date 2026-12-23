namespace PaperRebuild.Domain.Entities;

public sealed class DocumentTextRegion
{
    public Guid Id { get; set; }
    public Guid IntelligenceId { get; set; }
    public Guid ProjectId { get; set; }
    public Guid PageId { get; set; }
    public int PageNumber { get; set; }
    public Guid FragmentId { get; set; }
    public string FragmentCode { get; set; } = string.Empty;
    public string ExternalRegionId { get; set; } = string.Empty;
    public string OcrText { get; set; } = string.Empty;
    public string DisplayText { get; set; } = string.Empty;
    public double Confidence { get; set; }
    public double PageX { get; set; }
    public double PageY { get; set; }
    public double PageWidth { get; set; }
    public double PageHeight { get; set; }
    public bool IsUserCorrected { get; set; }
    public string? CorrectionNote { get; set; }
    public Guid? CorrectedByUserId { get; set; }
    public DateTimeOffset? CorrectedAt { get; set; }
    public string SourceLayer { get; set; } = "ocr_transcription_derived";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public DocumentPageIntelligence Intelligence { get; set; } = null!;
    public Project Project { get; set; } = null!;
    public DocumentPage Page { get; set; } = null!;
    public Fragment Fragment { get; set; } = null!;
    public User? CorrectedByUser { get; set; }
}
