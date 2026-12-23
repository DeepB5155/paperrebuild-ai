namespace PaperRebuild.Domain.Entities;

public sealed class AuditEvent
{
    public Guid Id { get; set; }
    public Guid? UserId { get; set; }
    public Guid? ProjectId { get; set; }
    public string Action { get; set; } = string.Empty;
    public string EntityType { get; set; } = string.Empty;
    public Guid? EntityId { get; set; }
    public string MetadataJson { get; set; } = "{}";
    public string? CorrelationId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public User? User { get; set; }
    public Project? Project { get; set; }
}
