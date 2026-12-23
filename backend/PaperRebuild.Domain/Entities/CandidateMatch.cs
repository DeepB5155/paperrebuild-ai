using PaperRebuild.Domain.Enums;

namespace PaperRebuild.Domain.Entities;

public sealed class CandidateMatch
{
    public Guid Id { get; set; }
    public Guid JobId { get; set; }
    public Guid FragmentAId { get; set; }
    public Guid FragmentBId { get; set; }
    public double Score { get; set; }
    public string ScoreBreakdownJson { get; set; } = "{}";
    public string? TransformationJson { get; set; }
    public int RankForA { get; set; } = 1;
    public string EdgeAClass { get; set; } = "unknown";
    public string EdgeBClass { get; set; } = "unknown";
    public CandidateMatchStatus Status { get; set; } = CandidateMatchStatus.Proposed;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public ReconstructionJob Job { get; set; } = null!;
    public Fragment FragmentA { get; set; } = null!;
    public Fragment FragmentB { get; set; } = null!;
}
