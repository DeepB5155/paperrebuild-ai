using PaperRebuild.Application.Common;
using PaperRebuild.Application.DTOs;

namespace PaperRebuild.Application.Abstractions;

public interface IProjectService
{
    Task<ProjectSummaryStatsDto> GetSummaryStatsAsync(Guid userId, CancellationToken cancellationToken);
    Task<PagedResult<ProjectDetailDto>> ListAsync(Guid userId, ProjectListQuery query, CancellationToken cancellationToken);
    Task<ProjectDetailDto> GetByIdAsync(Guid userId, Guid projectId, CancellationToken cancellationToken);
    Task<ProjectDetailDto> CreateAsync(Guid userId, CreateProjectRequest request, CancellationToken cancellationToken);
    Task<ProjectDetailDto> UpdateAsync(Guid userId, Guid projectId, UpdateProjectRequest request, CancellationToken cancellationToken);
    Task<ProjectDetailDto> SetArchivedAsync(Guid userId, Guid projectId, bool archived, CancellationToken cancellationToken);
    Task DeleteAsync(Guid userId, Guid projectId, CancellationToken cancellationToken);
}

public interface IDocumentPageService
{
    Task<IReadOnlyList<DocumentPageDto>> ListByProjectAsync(Guid userId, Guid projectId, CancellationToken cancellationToken);
    Task<DocumentPageDto> GetByIdAsync(Guid userId, Guid pageId, CancellationToken cancellationToken);
    Task<DocumentPageDto> CreateAsync(Guid userId, Guid projectId, CreatePageRequest request, CancellationToken cancellationToken);
    Task<DocumentPageDto> UpdateAsync(Guid userId, Guid pageId, UpdatePageRequest request, CancellationToken cancellationToken);
    Task<IReadOnlyList<DocumentPageDto>> ReorderAsync(Guid userId, Guid projectId, ReorderPagesRequest request, CancellationToken cancellationToken);
    Task DeleteAsync(Guid userId, Guid pageId, CancellationToken cancellationToken);
}
