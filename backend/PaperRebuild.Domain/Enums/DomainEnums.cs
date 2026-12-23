namespace PaperRebuild.Domain.Enums;

public enum InputMode
{
    Individual = 1,
    Combined = 2,
    Mixed = 3
}

public enum OutputMode
{
    Original = 1,
    Enhanced = 2,
    Both = 3
}

public enum PageMode
{
    Single = 1,
    Multiple = 2,
    Both = 3
}

public enum CutType
{
    Straight = 1,
    Irregular = 2,
    Mixed = 3
}

public enum ProjectStatus
{
    Draft = 1,
    Uploading = 2,
    Processing = 3,
    ReviewRequired = 4,
    Reconstructed = 5,
    Exported = 6,
    Failed = 7,
    Archived = 8
}

public enum PageStatus
{
    Draft = 1,
    Ready = 2,
    Processing = 3,
    ReviewRequired = 4,
    Completed = 5,
    Failed = 6
}

public enum UploadType
{
    Individual = 1,
    Combined = 2
}

public enum EdgeType
{
    Unknown = 0,
    Straight = 1,
    Irregular = 2,
    Mixed = 3
}

public enum FragmentDetectionStatus
{
    Detected = 1,
    Reviewed = 2,
    Corrected = 3,
    Rejected = 4
}

public enum JobStatus
{
    Queued = 1,
    Processing = 2,
    RequiresReview = 3,
    Completed = 4,
    Failed = 5,
    Cancelled = 6
}

public enum CandidateMatchStatus
{
    Proposed = 1,
    Accepted = 2,
    Rejected = 3,
    Reviewed = 4
}

public enum PlacementSource
{
    Automatic = 1,
    Manual = 2
}

public enum ExportFormat
{
    Png = 1,
    Jpg = 2,
    Pdf = 3
}

public enum ExportOutputType
{
    Original = 1,
    Enhanced = 2,
    AiFill = 3
}

public enum QualityStatus
{
    Good = 1,
    Warning = 2,
    Poor = 3
}
