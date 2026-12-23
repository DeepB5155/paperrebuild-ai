using PaperRebuild.Application.Common;
using PaperRebuild.Domain.Enums;

namespace PaperRebuild.Application.DTOs;

public sealed record ProjectSummaryStatsDto(
    int TotalProjects,
    int ActiveProjects,
    int ReconstructedProjects,
    int ArchivedProjects);

public sealed record ProjectDetailDto(
    Guid Id,
    Guid UserId,
    string Name,
    string? Description,
    InputMode InputMode,
    OutputMode OutputMode,
    PageMode PageMode,
    CutType CutType,
    IReadOnlyList<string> ContentTypes,
    string DefaultPageSize,
    int DefaultPageWidth,
    int DefaultPageHeight,
    ProjectStatus Status,
    bool IsArchived,
    int PageCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record CreateProjectRequest(
    string Name,
    string? Description = null,
    InputMode InputMode = InputMode.Mixed,
    OutputMode OutputMode = OutputMode.Both,
    PageMode PageMode = PageMode.Single,
    CutType CutType = CutType.Mixed,
    IReadOnlyList<string>? ContentTypes = null,
    string? DefaultPageSize = "A4",
    int? DefaultPageWidth = null,
    int? DefaultPageHeight = null,
    int InitialPageCount = 1);

public sealed record UpdateProjectRequest(
    string Name,
    string? Description,
    InputMode InputMode,
    OutputMode OutputMode,
    PageMode PageMode,
    CutType CutType,
    IReadOnlyList<string> ContentTypes,
    string DefaultPageSize,
    int? DefaultPageWidth,
    int? DefaultPageHeight);

public sealed record ProjectListQuery(
    int Page = 1,
    int PageSize = 20,
    string? SortBy = "updatedAt",
    SortDirection SortDirection = SortDirection.Desc,
    string? Search = null,
    ProjectStatus? Status = null,
    bool IncludeArchived = false);

public sealed record CreatePageRequest(
    int? PageNumber = null,
    string? PageSize = null,
    int? Width = null,
    int? Height = null);

public sealed record UpdatePageRequest(
    int? PageNumber = null,
    string? PageSize = null,
    int? Width = null,
    int? Height = null,
    PageStatus? Status = null);

public sealed record ReorderPagesRequest(IReadOnlyList<Guid> OrderedPageIds);
