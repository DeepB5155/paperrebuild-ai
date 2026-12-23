using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.DTOs;

namespace PaperRebuild.Api.Controllers;

[ApiController]
[Authorize]
[ApiVersion("1.0")]
public sealed class JobsController(
    ICurrentUserService currentUserService,
    IJobManagementService jobService) : ControllerBase
{
    [HttpGet("/api/v{version:apiVersion}/pages/{pageId:guid}/jobs")]
    [ProducesResponseType(typeof(IReadOnlyList<ReconstructionJobDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ReconstructionJobDto>>> ListPageJobs(
        Guid pageId,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await jobService.ListPageJobsAsync(userId, pageId, cancellationToken));
    }

    [HttpGet("/api/v{version:apiVersion}/jobs/{jobId:guid}")]
    [ProducesResponseType(typeof(ReconstructionJobDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ReconstructionJobDto>> GetJob(
        Guid jobId,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await jobService.GetJobAsync(userId, jobId, cancellationToken));
    }

    [HttpPost("/api/v{version:apiVersion}/jobs/{jobId:guid}/cancel")]
    [ProducesResponseType(typeof(ReconstructionJobDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ReconstructionJobDto>> CancelJob(
        Guid jobId,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await jobService.CancelJobAsync(userId, jobId, cancellationToken));
    }

    [HttpPost("/api/v{version:apiVersion}/jobs/{jobId:guid}/retry")]
    [ProducesResponseType(typeof(ReconstructionJobDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ReconstructionJobDto>> RetryJob(
        Guid jobId,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await jobService.RetryJobAsync(userId, jobId, cancellationToken));
    }
}
