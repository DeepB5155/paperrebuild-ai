using PaperRebuild.Application.DTOs;

namespace PaperRebuild.Application.Abstractions;

public interface IJobManagementService
{
    Task<IReadOnlyList<ReconstructionJobDto>> ListPageJobsAsync(
        Guid userId,
        Guid pageId,
        CancellationToken cancellationToken);

    Task<ReconstructionJobDto> GetJobAsync(
        Guid userId,
        Guid jobId,
        CancellationToken cancellationToken);

    Task<ReconstructionJobDto> CancelJobAsync(
        Guid userId,
        Guid jobId,
        CancellationToken cancellationToken);

    Task<ReconstructionJobDto> RetryJobAsync(
        Guid userId,
        Guid jobId,
        CancellationToken cancellationToken);
}
