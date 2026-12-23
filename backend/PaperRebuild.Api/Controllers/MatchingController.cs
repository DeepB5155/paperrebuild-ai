using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.Common;
using PaperRebuild.Application.DTOs;

namespace PaperRebuild.Api.Controllers;

[ApiController]
[Authorize]
[ApiVersion("1.0")]
public sealed class MatchingController(
    ICurrentUserService currentUserService,
    IMatchingService matchingService) : ControllerBase
{
    [HttpPost("/api/v{version:apiVersion}/pages/{pageId:guid}/match")]
    [ProducesResponseType(typeof(RunMatchingResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<RunMatchingResponse>> RunForPage(
        Guid pageId,
        [FromBody] RunMatchingRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await matchingService.RunForPageAsync(
            userId, pageId, request ?? new RunMatchingRequest(), cancellationToken));
    }

    [HttpGet("/api/v{version:apiVersion}/pages/{pageId:guid}/matches")]
    [ProducesResponseType(typeof(PagedResult<CandidateMatchDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<CandidateMatchDto>>> ListLatestByPage(
        Guid pageId,
        [FromQuery] CandidateMatchListQuery query,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await matchingService.ListLatestByPageAsync(userId, pageId, query, cancellationToken));
    }

    [HttpGet("/api/v{version:apiVersion}/jobs/{jobId:guid}/matches")]
    [ProducesResponseType(typeof(PagedResult<CandidateMatchDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<CandidateMatchDto>>> ListByJob(
        Guid jobId,
        [FromQuery] CandidateMatchListQuery query,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await matchingService.ListByJobAsync(userId, jobId, query, cancellationToken));
    }

    [HttpPatch("/api/v{version:apiVersion}/matches/{matchId:guid}")]
    [ProducesResponseType(typeof(CandidateMatchDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<CandidateMatchDto>> UpdateStatus(
        Guid matchId,
        [FromBody] UpdateCandidateMatchStatusRequest request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await matchingService.UpdateStatusAsync(userId, matchId, request, cancellationToken));
    }
}
