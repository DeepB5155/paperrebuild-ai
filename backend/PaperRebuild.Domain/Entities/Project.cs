using PaperRebuild.Domain.Enums;

namespace PaperRebuild.Domain.Entities;

public sealed class Project
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public InputMode InputMode { get; set; } = InputMode.Mixed;
    public OutputMode OutputMode { get; set; } = OutputMode.Both;
    public PageMode PageMode { get; set; } = PageMode.Single;
    public CutType CutType { get; set; } = CutType.Mixed;
    public string ContentTypesJson { get; set; } = "[]";
    public string? DefaultPageSize { get; set; }
    public int? DefaultPageWidth { get; set; }
    public int? DefaultPageHeight { get; set; }
    public ProjectStatus Status { get; set; } = ProjectStatus.Draft;
    public bool IsArchived { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public User User { get; set; } = null!;
    public ICollection<DocumentPage> Pages { get; set; } = new List<DocumentPage>();
    public ICollection<Upload> Uploads { get; set; } = new List<Upload>();
    public ICollection<ExportedFile> ExportedFiles { get; set; } = new List<ExportedFile>();
}
