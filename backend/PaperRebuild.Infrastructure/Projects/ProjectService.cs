using System.Text.Json;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.Common;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Application.Validators;
using PaperRebuild.Domain.Entities;
using PaperRebuild.Domain.Enums;
using PaperRebuild.Domain.Exceptions;
using PaperRebuild.Infrastructure.Persistence;

namespace PaperRebuild.Infrastructure.Projects;

public sealed class ProjectService(
    PaperRebuildDbContext dbContext,
    IResourceOwnershipService ownershipService,
    ICorrelationIdAccessor correlationIdAccessor,
    TimeProvider timeProvider,
    IValidator<CreateProjectRequest> createValidator,
    IValidator<UpdateProjectRequest> updateValidator,
    IValidator<ProjectListQuery> listQueryValidator) : IProjectService
{
    public async Task<ProjectSummaryStatsDto> GetSummaryStatsAsync(Guid userId, CancellationToken cancellationToken)
    {
        var stats = await dbContext.Projects
            .AsNoTracking()
            .Where(p => p.UserId == userId)
            .GroupBy(_ => 1)
            .Select(g => new ProjectSummaryStatsDto(
                g.Count(),
                g.Count(p => !p.IsArchived),
                g.Count(p => !p.IsArchived && (p.Status == ProjectStatus.Reconstructed || p.Status == ProjectStatus.Exported)),
                g.Count(p => p.IsArchived)))
            .SingleOrDefaultAsync(cancellationToken);

        return stats ?? new ProjectSummaryStatsDto(0, 0, 0, 0);
    }

    public async Task<PagedResult<ProjectDetailDto>> ListAsync(
        Guid userId,
        ProjectListQuery query,
        CancellationToken cancellationToken)
    {
        await listQueryValidator.ValidateAndThrowDomainAsync(query, cancellationToken);

        var baseQuery = dbContext.Projects
            .AsNoTracking()
            .Where(p =>
                p.UserId == userId ||
                dbContext.ProjectShares.Any(ps =>
                    ps.ProjectId == p.Id &&
                    ps.Workspace.Members.Any(m => m.UserId == userId)));

        if (!query.IncludeArchived)
        {
            baseQuery = baseQuery.Where(p => !p.IsArchived);
        }

        if (query.Status.HasValue)
        {
            baseQuery = baseQuery.Where(p => p.Status == query.Status.Value);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var pattern = $"%{query.Search.Trim()}%";
            baseQuery = baseQuery.Where(p =>
                EF.Functions.ILike(p.Name, pattern) ||
                (p.Description != null && EF.Functions.ILike(p.Description, pattern)));
        }

        var isAsc = query.SortDirection == SortDirection.Asc;
        baseQuery = (query.SortBy?.Trim().ToLowerInvariant()) switch
        {
            "name" => isAsc ? baseQuery.OrderBy(p => p.Name) : baseQuery.OrderByDescending(p => p.Name),
            "status" => isAsc ? baseQuery.OrderBy(p => p.Status) : baseQuery.OrderByDescending(p => p.Status),
            "createdat" => isAsc ? baseQuery.OrderBy(p => p.CreatedAt) : baseQuery.OrderByDescending(p => p.CreatedAt),
            _ => isAsc ? baseQuery.OrderBy(p => p.UpdatedAt) : baseQuery.OrderByDescending(p => p.UpdatedAt)
        };

        var pagedEntities = await baseQuery
            .Select(p => new
            {
                Project = p,
                PageCount = p.Pages.Count
            })
            .ToPagedResultAsync(new PagedRequest(query.Page, query.PageSize, query.SortBy, query.SortDirection, query.Search), cancellationToken);

        var items = pagedEntities.Items
            .Select(x => MapToDto(x.Project, x.PageCount))
            .ToList();

        return new PagedResult<ProjectDetailDto>(items, pagedEntities.Page, pagedEntities.PageSize, pagedEntities.TotalCount);
    }

    public async Task<ProjectDetailDto> GetByIdAsync(Guid userId, Guid projectId, CancellationToken cancellationToken)
    {
        await ownershipService.EnsureProjectReadAccessAsync(projectId, userId, cancellationToken);

        var row = await dbContext.Projects
            .AsNoTracking()
            .Where(p => p.Id == projectId)
            .Select(p => new { Project = p, PageCount = p.Pages.Count })
            .SingleAsync(cancellationToken);

        return MapToDto(row.Project, row.PageCount);
    }

    public async Task<ProjectDetailDto> CreateAsync(Guid userId, CreateProjectRequest request, CancellationToken cancellationToken)
    {
        await createValidator.ValidateAndThrowDomainAsync(request, cancellationToken);

        var now = timeProvider.GetUtcNow();
        var (preset, width, height) = PageSizePresetResolver.Resolve(
            request.DefaultPageSize, request.DefaultPageWidth, request.DefaultPageHeight);

        var contentTypes = NormalizeContentTypes(request.ContentTypes);
        var pageCount = request.PageMode == PageMode.Single ? 1 : request.InitialPageCount;

        var project = new Project
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Name = request.Name.Trim(),
            Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
            InputMode = request.InputMode,
            OutputMode = request.OutputMode,
            PageMode = request.PageMode,
            CutType = request.CutType,
            ContentTypesJson = JsonSerializer.Serialize(contentTypes),
            DefaultPageSize = preset,
            DefaultPageWidth = width,
            DefaultPageHeight = height,
            Status = ProjectStatus.Draft,
            IsArchived = false,
            CreatedAt = now,
            UpdatedAt = now
        };

        for (var i = 1; i <= pageCount; i++)
        {
            project.Pages.Add(new DocumentPage
            {
                Id = Guid.NewGuid(),
                ProjectId = project.Id,
                PageNumber = i,
                PageSize = preset,
                Width = width,
                Height = height,
                Status = PageStatus.Draft,
                CreatedAt = now,
                UpdatedAt = now
            });
        }

        dbContext.Projects.Add(project);
        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = project.Id,
            Action = "project.created",
            EntityType = "project",
            EntityId = project.Id,
            MetadataJson = JsonSerializer.Serialize(new { project.Name, pageCount, preset }),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        return MapToDto(project, pageCount);
    }

    public async Task<ProjectDetailDto> UpdateAsync(
        Guid userId,
        Guid projectId,
        UpdateProjectRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureProjectOwnerAsync(projectId, userId, cancellationToken);
        await updateValidator.ValidateAndThrowDomainAsync(request, cancellationToken);

        var project = await dbContext.Projects
            .Include(p => p.Pages)
            .SingleAsync(p => p.Id == projectId, cancellationToken);

        if (request.PageMode == PageMode.Single && project.Pages.Count > 1)
        {
            throw new DomainValidationException(
                "Cannot switch to Single page mode while the project has multiple pages. Remove extra pages first.");
        }

        var now = timeProvider.GetUtcNow();
        var (preset, width, height) = PageSizePresetResolver.Resolve(
            request.DefaultPageSize, request.DefaultPageWidth, request.DefaultPageHeight);

        project.Name = request.Name.Trim();
        project.Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        project.InputMode = request.InputMode;
        project.OutputMode = request.OutputMode;
        project.PageMode = request.PageMode;
        project.CutType = request.CutType;
        project.ContentTypesJson = JsonSerializer.Serialize(NormalizeContentTypes(request.ContentTypes));
        project.DefaultPageSize = preset;
        project.DefaultPageWidth = width;
        project.DefaultPageHeight = height;
        project.UpdatedAt = now;

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = project.Id,
            Action = "project.updated",
            EntityType = "project",
            EntityId = project.Id,
            MetadataJson = JsonSerializer.Serialize(new { project.Name, preset }),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        return MapToDto(project, project.Pages.Count);
    }

    public async Task<ProjectDetailDto> SetArchivedAsync(
        Guid userId,
        Guid projectId,
        bool archived,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureProjectOwnerAsync(projectId, userId, cancellationToken);

        var project = await dbContext.Projects
            .Include(p => p.Pages)
            .SingleAsync(p => p.Id == projectId, cancellationToken);

        var now = timeProvider.GetUtcNow();
        project.IsArchived = archived;
        project.Status = archived
            ? ProjectStatus.Archived
            : (project.Status == ProjectStatus.Archived ? ProjectStatus.Draft : project.Status);
        project.UpdatedAt = now;

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = project.Id,
            Action = archived ? "project.archived" : "project.unarchived",
            EntityType = "project",
            EntityId = project.Id,
            MetadataJson = "{}",
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        return MapToDto(project, project.Pages.Count);
    }

    public async Task DeleteAsync(Guid userId, Guid projectId, CancellationToken cancellationToken)
    {
        await ownershipService.EnsureStrictProjectOwnerAsync(projectId, userId, cancellationToken);

        var project = await dbContext.Projects.SingleAsync(p => p.Id == projectId, cancellationToken);
        var now = timeProvider.GetUtcNow();

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = null,
            Action = "project.deleted",
            EntityType = "project",
            EntityId = project.Id,
            MetadataJson = JsonSerializer.Serialize(new { project.Name }),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });

        dbContext.Projects.Remove(project);
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static IReadOnlyList<string> NormalizeContentTypes(IReadOnlyList<string>? contentTypes)
    {
        if (contentTypes is null || contentTypes.Count == 0)
        {
            return ["mixed"];
        }

        return contentTypes
            .Select(c => c.Trim().ToLowerInvariant())
            .Where(c => !string.IsNullOrEmpty(c))
            .Distinct()
            .ToList();
    }

    private static ProjectDetailDto MapToDto(Project project, int pageCount)
    {
        var contentTypes = JsonSerializer.Deserialize<List<string>>(project.ContentTypesJson) ?? ["mixed"];
        var (preset, width, height) = PageSizePresetResolver.Resolve(
            project.DefaultPageSize, project.DefaultPageWidth, project.DefaultPageHeight);

        return new ProjectDetailDto(
            project.Id,
            project.UserId,
            project.Name,
            project.Description,
            project.InputMode,
            project.OutputMode,
            project.PageMode,
            project.CutType,
            contentTypes,
            preset,
            width,
            height,
            project.Status,
            project.IsArchived,
            pageCount,
            project.CreatedAt,
            project.UpdatedAt);
    }
}
