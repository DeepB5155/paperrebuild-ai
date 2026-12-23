using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.DTOs;

namespace PaperRebuild.Api.Controllers;

[ApiController]
[Authorize]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/pages")]
public sealed class PagesController(
    ICurrentUserService currentUserService,
    IDocumentPageService pageService) : ControllerBase
{
    [HttpGet("{pageId:guid}")]
    [ProducesResponseType(typeof(DocumentPageDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<DocumentPageDto>> GetById(Guid pageId, CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await pageService.GetByIdAsync(userId, pageId, cancellationToken));
    }

    [HttpPatch("{pageId:guid}")]
    [ProducesResponseType(typeof(DocumentPageDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<DocumentPageDto>> Update(
        Guid pageId,
        [FromBody] UpdatePageRequest request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await pageService.UpdateAsync(userId, pageId, request, cancellationToken));
    }

    [HttpDelete("{pageId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(Guid pageId, CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        await pageService.DeleteAsync(userId, pageId, cancellationToken);
        return NoContent();
    }
}
