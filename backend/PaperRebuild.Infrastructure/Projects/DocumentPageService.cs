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

public sealed class DocumentPageService(
    PaperRebuildDbContext dbContext,
    IResourceOwnershipService ownershipService,
    ICorrelationIdAccessor correlationIdAccessor,
    TimeProvider timeProvider,
    IValidator<CreatePageRequest> createValidator,
    IValidator<UpdatePageRequest> updateValidator,
    IValidator<ReorderPagesRequest> reorderValidator) : IDocumentPageService
{
    public async Task<IReadOnlyList<DocumentPageDto>> ListByProjectAsync(
        Guid userId,
        Guid projectId,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureProjectOwnerAsync(projectId, userId, cancellationToken);

        return await dbContext.DocumentPages
            .AsNoTracking()
            .Where(p => p.ProjectId == projectId)
            .OrderBy(p => p.PageNumber)
            .Select(p => MapToDto(p))
            .ToListAsync(cancellationToken);
    }

    public async Task<DocumentPageDto> GetByIdAsync(Guid userId, Guid pageId, CancellationToken cancellationToken)
    {
        await ownershipService.EnsurePageOwnerAsync(pageId, userId, cancellationToken);

        var page = await dbContext.DocumentPages
            .AsNoTracking()
            .SingleAsync(p => p.Id == pageId, cancellationToken);

        return MapToDto(page);
    }

    public async Task<DocumentPageDto> CreateAsync(
        Guid userId,
        Guid projectId,
        CreatePageRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureProjectOwnerAsync(projectId, userId, cancellationToken);
        await createValidator.ValidateAndThrowDomainAsync(request, cancellationToken);

        var project = await dbContext.Projects
            .Include(p => p.Pages)
            .SingleAsync(p => p.Id == projectId, cancellationToken);

        if (project.PageMode == PageMode.Single && project.Pages.Count >= 1)
        {
            throw new DomainValidationException("Single-page projects can only contain one page.");
        }

        var nextNumber = request.PageNumber ?? (project.Pages.Count == 0 ? 1 : project.Pages.Max(p => p.PageNumber) + 1);
        if (project.Pages.Any(p => p.PageNumber == nextNumber))
        {
            throw new ConflictException($"Page number {nextNumber} already exists in this project.");
        }

        var (preset, width, height) = PageSizePresetResolver.Resolve(
            request.PageSize ?? project.DefaultPageSize,
            request.Width ?? project.DefaultPageWidth,
            request.Height ?? project.DefaultPageHeight);

        var now = timeProvider.GetUtcNow();
        var page = new DocumentPage
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            PageNumber = nextNumber,
            PageSize = preset,
            Width = width,
            Height = height,
            Status = PageStatus.Draft,
            CreatedAt = now,
            UpdatedAt = now
        };

        project.UpdatedAt = now;
        dbContext.DocumentPages.Add(page);
        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = projectId,
            Action = "page.created",
            EntityType = "document_page",
            EntityId = page.Id,
            MetadataJson = JsonSerializer.Serialize(new { page.PageNumber, preset, width, height }),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        return MapToDto(page);
    }

    public async Task<DocumentPageDto> UpdateAsync(
        Guid userId,
        Guid pageId,
        UpdatePageRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsurePageOwnerAsync(pageId, userId, cancellationToken);
        await updateValidator.ValidateAndThrowDomainAsync(request, cancellationToken);

        var page = await dbContext.DocumentPages
            .Include(p => p.Project)
            .SingleAsync(p => p.Id == pageId, cancellationToken);

        if (request.PageNumber.HasValue && request.PageNumber.Value != page.PageNumber)
        {
            var numberTaken = await dbContext.DocumentPages.AnyAsync(
                p => p.ProjectId == page.ProjectId && p.Id != pageId && p.PageNumber == request.PageNumber.Value,
                cancellationToken);

            if (numberTaken)
            {
                throw new ConflictException($"Page number {request.PageNumber.Value} is already assigned in this project.");
            }

            page.PageNumber = request.PageNumber.Value;
        }

        if (request.PageSize is not null || request.Width.HasValue || request.Height.HasValue)
        {
            var (preset, width, height) = PageSizePresetResolver.Resolve(
                request.PageSize ?? page.PageSize,
                request.Width ?? (request.PageSize is not null && !string.Equals(request.PageSize, page.PageSize, StringComparison.OrdinalIgnoreCase) ? null : page.Width),
                request.Height ?? (request.PageSize is not null && !string.Equals(request.PageSize, page.PageSize, StringComparison.OrdinalIgnoreCase) ? null : page.Height));

            page.PageSize = preset;
            page.Width = width;
            page.Height = height;
        }

        if (request.Status.HasValue)
        {
            page.Status = request.Status.Value;
        }

        var now = timeProvider.GetUtcNow();
        page.UpdatedAt = now;
        page.Project.UpdatedAt = now;

        await dbContext.SaveChangesAsync(cancellationToken);
        return MapToDto(page);
    }

    public async Task<IReadOnlyList<DocumentPageDto>> ReorderAsync(
        Guid userId,
        Guid projectId,
        ReorderPagesRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureProjectOwnerAsync(projectId, userId, cancellationToken);
        await reorderValidator.ValidateAndThrowDomainAsync(request, cancellationToken);

        var pages = await dbContext.DocumentPages
            .Where(p => p.ProjectId == projectId)
            .ToListAsync(cancellationToken);

        if (pages.Count != request.OrderedPageIds.Count)
        {
            throw new DomainValidationException(
                $"OrderedPageIds must include all {pages.Count} pages belonging to this project.");
        }

        var pageMap = pages.ToDictionary(p => p.Id);
        foreach (var id in request.OrderedPageIds)
        {
            if (!pageMap.ContainsKey(id))
            {
                throw new DomainValidationException($"Page '{id}' does not belong to project '{projectId}'.");
            }
        }

        var now = timeProvider.GetUtcNow();
        var tempOffset = pages.Max(p => p.PageNumber) + 1000;
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        // Temporarily offset page numbers (staying >= 1) inside the transaction to avoid unique constraint collisions.
        for (var i = 0; i < request.OrderedPageIds.Count; i++)
        {
            pageMap[request.OrderedPageIds[i]].PageNumber = tempOffset + i + 1;
        }
        await dbContext.SaveChangesAsync(cancellationToken);

        for (var i = 0; i < request.OrderedPageIds.Count; i++)
        {
            var page = pageMap[request.OrderedPageIds[i]];
            page.PageNumber = i + 1;
            page.UpdatedAt = now;
        }
        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return pages
            .OrderBy(p => p.PageNumber)
            .Select(MapToDto)
            .ToList();
    }

    public async Task DeleteAsync(Guid userId, Guid pageId, CancellationToken cancellationToken)
    {
        await ownershipService.EnsurePageOwnerAsync(pageId, userId, cancellationToken);

        var target = await dbContext.DocumentPages
            .SingleAsync(p => p.Id == pageId, cancellationToken);

        var siblings = await dbContext.DocumentPages
            .Where(p => p.ProjectId == target.ProjectId)
            .OrderBy(p => p.PageNumber)
            .ToListAsync(cancellationToken);

        if (siblings.Count <= 1)
        {
            throw new DomainValidationException("A project must keep at least one page.");
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        dbContext.DocumentPages.Remove(target);
        await dbContext.SaveChangesAsync(cancellationToken);

        var remaining = siblings.Where(p => p.Id != pageId).ToList();
        var now = timeProvider.GetUtcNow();
        var tempOffset = remaining.Max(p => p.PageNumber) + 1000;

        for (var i = 0; i < remaining.Count; i++)
        {
            remaining[i].PageNumber = tempOffset + i + 1;
        }
        await dbContext.SaveChangesAsync(cancellationToken);

        for (var i = 0; i < remaining.Count; i++)
        {
            remaining[i].PageNumber = i + 1;
            remaining[i].UpdatedAt = now;
        }
        await dbContext.SaveChangesAsync(cancellationToken);

        await transaction.CommitAsync(cancellationToken);
    }

    private static DocumentPageDto MapToDto(DocumentPage p) =>
        new(p.Id, p.ProjectId, p.PageNumber, p.PageSize, p.Width, p.Height, p.Status, p.CreatedAt, p.UpdatedAt);
}
