namespace PaperRebuild.Application.Abstractions;

public sealed record DependencyHealthDto(
    string Name,
    string Status,
    double DurationMs,
    string? Detail = null);

public sealed record SystemStatusResponse(
    string Service,
    string Version,
    string Environment,
    string Status,
    string CorrelationId,
    DateTimeOffset TimestampUtc,
    IReadOnlyList<DependencyHealthDto> Dependencies);

public interface ISystemStatusService
{
    Task<SystemStatusResponse> CheckReadinessAsync(CancellationToken cancellationToken);
}
