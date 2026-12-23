using PaperRebuild.Domain.Enums;

namespace PaperRebuild.Domain.Entities;

public sealed class FragmentPlacement
{
    public Guid Id { get; set; }
    public Guid VersionId { get; set; }
    public Guid FragmentId { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double Rotation { get; set; }
    public double Scale { get; set; } = 1.0;
    public double? Confidence { get; set; }
    public bool IsLocked { get; set; }
    public bool IsVerified { get; set; }
    public PlacementSource PlacementSource { get; set; } = PlacementSource.Automatic;
    public DateTimeOffset CreatedAt { get; set; }

    public ReconstructionVersion Version { get; set; } = null!;
    public Fragment Fragment { get; set; } = null!;
}
