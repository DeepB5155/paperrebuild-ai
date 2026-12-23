using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.DTOs;

namespace PaperRebuild.Api.Controllers;

[ApiController]
[Authorize]
[ApiVersion("1.0")]
public sealed class MultiPageController(
    ICurrentUserService currentUserService,
    IMultiPageService multiPageService) : ControllerBase
{
    [HttpPost("/api/v{version:apiVersion}/projects/{projectId:guid}/multipage/analyze")]
    [ProducesResponseType(typeof(MultiPageIntelligenceDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<MultiPageIntelligenceDto>> Analyze(
        Guid projectId,
        [FromBody] AnalyzeMultiPageRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await multiPageService.AnalyzeProjectAsync(
            userId, projectId, request ?? new AnalyzeMultiPageRequest(), cancellationToken));
    }

    [HttpPost("/api/v{version:apiVersion}/projects/{projectId:guid}/multipage/apply")]
    [ProducesResponseType(typeof(ApplyMultiPageGroupingResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApplyMultiPageGroupingResponse>> Apply(
        Guid projectId,
        [FromBody] ApplyMultiPageGroupingRequest request,
        CancellationToken cancellationToken = default)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await multiPageService.ApplyGroupingAsync(userId, projectId, request, cancellationToken));
    }
}
