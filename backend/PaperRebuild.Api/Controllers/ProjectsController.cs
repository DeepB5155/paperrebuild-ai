using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.Common;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Enums;

namespace PaperRebuild.Api.Controllers;

[ApiController]
[Authorize]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/projects")]
public sealed class ProjectsController(
    ICurrentUserService currentUserService,
    IProjectService projectService,
    IDocumentPageService pageService) : ControllerBase
{
    [HttpGet("summary")]
    [ProducesResponseType(typeof(ProjectSummaryStatsDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ProjectSummaryStatsDto>> GetSummary(CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await projectService.GetSummaryStatsAsync(userId, cancellationToken));
    }

    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<ProjectDetailDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<ProjectDetailDto>>> List(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? sortBy = "updatedAt",
        [FromQuery] SortDirection sortDirection = SortDirection.Desc,
        [FromQuery] string? search = null,
        [FromQuery] ProjectStatus? status = null,
        [FromQuery] bool includeArchived = false,
        CancellationToken cancellationToken = default)
    {
        var userId = currentUserService.GetRequiredUserId();
        var query = new ProjectListQuery(page, pageSize, sortBy, sortDirection, search, status, includeArchived);
        return Ok(await projectService.ListAsync(userId, query, cancellationToken));
    }

    [HttpGet("{projectId:guid}")]
    [ProducesResponseType(typeof(ProjectDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ProjectDetailDto>> GetById(Guid projectId, CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await projectService.GetByIdAsync(userId, projectId, cancellationToken));
    }

    [HttpPost]
    [ProducesResponseType(typeof(ProjectDetailDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ProjectDetailDto>> Create(
        [FromBody] CreateProjectRequest request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var created = await projectService.CreateAsync(userId, request, cancellationToken);
        return CreatedAtAction(nameof(GetById), new { version = "1.0", projectId = created.Id }, created);
    }

    [HttpPatch("{projectId:guid}")]
    [ProducesResponseType(typeof(ProjectDetailDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ProjectDetailDto>> Update(
        Guid projectId,
        [FromBody] UpdateProjectRequest request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await projectService.UpdateAsync(userId, projectId, request, cancellationToken));
    }

    [HttpPost("{projectId:guid}/archive")]
    [ProducesResponseType(typeof(ProjectDetailDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ProjectDetailDto>> Archive(Guid projectId, CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await projectService.SetArchivedAsync(userId, projectId, archived: true, cancellationToken));
    }

    [HttpPost("{projectId:guid}/unarchive")]
    [ProducesResponseType(typeof(ProjectDetailDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ProjectDetailDto>> Unarchive(Guid projectId, CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await projectService.SetArchivedAsync(userId, projectId, archived: false, cancellationToken));
    }

    [HttpDelete("{projectId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(Guid projectId, CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        await projectService.DeleteAsync(userId, projectId, cancellationToken);
        return NoContent();
    }

    [HttpGet("{projectId:guid}/pages")]
    [ProducesResponseType(typeof(IReadOnlyList<DocumentPageDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<DocumentPageDto>>> ListPages(
        Guid projectId,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await pageService.ListByProjectAsync(userId, projectId, cancellationToken));
    }

    [HttpPost("{projectId:guid}/pages")]
    [ProducesResponseType(typeof(DocumentPageDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<DocumentPageDto>> CreatePage(
        Guid projectId,
        [FromBody] CreatePageRequest request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var created = await pageService.CreateAsync(userId, projectId, request, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, created);
    }

    [HttpPut("{projectId:guid}/pages/reorder")]
    [ProducesResponseType(typeof(IReadOnlyList<DocumentPageDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<DocumentPageDto>>> ReorderPages(
        Guid projectId,
        [FromBody] ReorderPagesRequest request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await pageService.ReorderAsync(userId, projectId, request, cancellationToken));
    }
}
