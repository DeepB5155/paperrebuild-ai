using PaperRebuild.Domain.Enums;

namespace PaperRebuild.Domain.Entities;

public sealed class ReconstructionJob
{
    public Guid Id { get; set; }
    public Guid PageId { get; set; }
    public string JobType { get; set; } = "reconstruction";
    public JobStatus Status { get; set; } = JobStatus.Queued;
    public short ProgressPercent { get; set; }
    public string? CurrentStage { get; set; }
    public string ConfigJson { get; set; } = "{}";
    public string? AlgorithmVersion { get; set; }
    public string? IdempotencyKey { get; set; }
    public int RetryCount { get; set; }
    public string? CorrelationId { get; set; }
    public string? ErrorCode { get; set; }
    public string? ErrorMessage { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public DocumentPage Page { get; set; } = null!;
    public ICollection<CandidateMatch> CandidateMatches { get; set; } = new List<CandidateMatch>();
    public ICollection<ReconstructionVersion> Versions { get; set; } = new List<ReconstructionVersion>();
}
