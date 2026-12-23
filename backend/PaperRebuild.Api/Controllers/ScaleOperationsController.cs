using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.DTOs;

namespace PaperRebuild.Api.Controllers;

[ApiController]
[Authorize]
[ApiVersion("1.0")]
public sealed class ScaleOperationsController(
    ICurrentUserService currentUserService,
    IScaleOperationsService scaleService) : ControllerBase
{
    [HttpPost("/api/v{version:apiVersion}/projects/{projectId:guid}/pages/{pageId:guid}/reconstruct-large-scale")]
    [ProducesResponseType(typeof(LargeScalePageSolveResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<LargeScalePageSolveResponse>> ReconstructLargeScale(
        Guid projectId,
        Guid pageId,
        [FromBody] ReconstructLargeScaleRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await scaleService.ReconstructLargeScaleAsync(
            userId, projectId, pageId, request ?? new ReconstructLargeScaleRequest(), cancellationToken));
    }

    [HttpGet("/api/v{version:apiVersion}/system/scale-benchmark")]
    [ProducesResponseType(typeof(Phase18StressReportDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<Phase18StressReportDto>> GetScaleBenchmark(
        [FromQuery] string scales = "200,500,1000",
        CancellationToken cancellationToken = default) =>
        Ok(await scaleService.GetStressBenchmarkReportAsync(scales, cancellationToken));
}
