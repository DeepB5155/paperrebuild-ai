using PaperRebuild.Domain.Enums;

namespace PaperRebuild.Domain.Entities;

public sealed class DocumentPage
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public int PageNumber { get; set; }
    public string? PageSize { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public PageStatus Status { get; set; } = PageStatus.Draft;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public Project Project { get; set; } = null!;
    public ICollection<Upload> Uploads { get; set; } = new List<Upload>();
    public ICollection<Fragment> Fragments { get; set; } = new List<Fragment>();
    public ICollection<ReconstructionJob> ReconstructionJobs { get; set; } = new List<ReconstructionJob>();
}
