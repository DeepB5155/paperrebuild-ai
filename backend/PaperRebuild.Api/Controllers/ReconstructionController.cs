using System.Text.Json;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.DTOs;

namespace PaperRebuild.Api.Controllers;

[ApiController]
[Authorize]
[ApiVersion("1.0")]
public sealed class ReconstructionController(
    ICurrentUserService currentUserService,
    IResourceOwnershipService ownershipService,
    IReconstructionSolverService solverService,
    IOriginalRenderService renderService,
    IReconstructionEditorService editorService,
    IAutoReconstructService autoReconstructService,
    IAutoReconstructProgressHub progressHub) : ControllerBase
{
    private static readonly JsonSerializerOptions CamelJson = new(JsonSerializerDefaults.Web);

    [HttpGet("/api/v{version:apiVersion}/pages/{pageId:guid}/auto-reconstruct/stream")]
    public async Task StreamAutoReconstructProgress(
        Guid pageId,
        CancellationToken cancellationToken = default)
    {
        var userId = currentUserService.GetRequiredUserId();
        await ownershipService.EnsurePageOwnerAsync(pageId, userId, cancellationToken);

        Response.Headers.ContentType = "text/event-stream";
        Response.Headers.CacheControl = "no-cache";
        Response.Headers.Connection = "keep-alive";
        Response.Headers["X-Accel-Buffering"] = "no";

        async Task WriteEventAsync(AutoReconstructProgressEvent evt)
        {
            var payload = JsonSerializer.Serialize(evt, CamelJson);
            await Response.WriteAsync($"data: {payload}\n\n", cancellationToken);
            await Response.Body.FlushAsync(cancellationToken);
        }

        using var subscription = progressHub.Subscribe(pageId);
        if (subscription.Latest is { Status: "running" })
        {
            await WriteEventAsync(subscription.Latest);
        }
        else
        {
            await Response.WriteAsync(": connected\n\n", cancellationToken);
            await Response.Body.FlushAsync(cancellationToken);
        }

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                using var heartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                heartbeatCts.CancelAfter(TimeSpan.FromSeconds(15));
                try
                {
                    var hasItem = await subscription.Reader.WaitToReadAsync(heartbeatCts.Token);
                    if (!hasItem)
                    {
                        break;
                    }

                    while (subscription.Reader.TryRead(out var evt))
                    {
                        await WriteEventAsync(evt);
                        if (evt.Status is "failed" || evt.Stage == "completed")
                        {
                            return;
                        }
                    }
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    await Response.WriteAsync(": ping\n\n", cancellationToken);
                    await Response.Body.FlushAsync(cancellationToken);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Client disconnected cleanly.
        }
    }
    [HttpPost("/api/v{version:apiVersion}/pages/{pageId:guid}/auto-reconstruct")]
    [ProducesResponseType(typeof(AutoReconstructResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<AutoReconstructResponse>> AutoReconstructPage(
        Guid pageId,
        [FromBody] AutoReconstructRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await autoReconstructService.RunAsync(
            userId, pageId, request ?? new AutoReconstructRequest(), cancellationToken));
    }
    [HttpPost("/api/v{version:apiVersion}/pages/{pageId:guid}/reconstruct")]
    [ProducesResponseType(typeof(ReconstructionVersionDetailDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ReconstructionVersionDetailDto>> SolveForPage(
        Guid pageId,
        [FromBody] RunGlobalSolveRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await solverService.SolvePageAsync(
            userId, pageId, request ?? new RunGlobalSolveRequest(), cancellationToken));
    }

    [HttpGet("/api/v{version:apiVersion}/pages/{pageId:guid}/reconstructions")]
    [ProducesResponseType(typeof(IReadOnlyList<ReconstructionVersionSummaryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ReconstructionVersionSummaryDto>>> ListByPage(
        Guid pageId,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await solverService.ListPageVersionsAsync(userId, pageId, cancellationToken));
    }

    [HttpGet("/api/v{version:apiVersion}/reconstructions/{versionId:guid}")]
    [ProducesResponseType(typeof(ReconstructionVersionDetailDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ReconstructionVersionDetailDto>> GetVersionDetail(
        Guid versionId,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await solverService.GetVersionDetailAsync(userId, versionId, cancellationToken));
    }

    [HttpPost("/api/v{version:apiVersion}/reconstructions/{versionId:guid}/apply-alternative")]
    [ProducesResponseType(typeof(ReconstructionVersionDetailDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ReconstructionVersionDetailDto>> ApplyAlternative(
        Guid versionId,
        [FromBody] ApplyAlternativeLayoutRequest request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await solverService.ApplyAlternativeLayoutAsync(userId, versionId, request, cancellationToken));
    }

    [HttpPost("/api/v{version:apiVersion}/reconstructions/{versionId:guid}/render-original")]
    [ProducesResponseType(typeof(RenderedVersionResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<RenderedVersionResponse>> RenderOriginal(
        Guid versionId,
        [FromBody] RenderOriginalRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await renderService.RenderVersionAsync(
            userId, versionId, request ?? new RenderOriginalRequest(), cancellationToken));
    }

    [HttpGet("/api/v{version:apiVersion}/reconstructions/{versionId:guid}/validation")]
    [ProducesResponseType(typeof(RenderOutputReportDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<RenderOutputReportDto>> GetValidationReport(
        Guid versionId,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await renderService.GetValidationReportAsync(userId, versionId, cancellationToken));
    }

    [HttpGet("/api/v{version:apiVersion}/reconstructions/{versionId:guid}/original-image")]
    public async Task<IActionResult> DownloadOriginalImage(
        Guid versionId,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var (stream, contentType, fileName) = await renderService.OpenOriginalImageStreamAsync(
            userId, versionId, cancellationToken);
        return File(stream, contentType, fileName);
    }

    [HttpGet("/api/v{version:apiVersion}/reconstructions/{versionId:guid}/preview-image")]
    public async Task<IActionResult> DownloadPreviewImage(
        Guid versionId,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var (stream, contentType, fileName) = await renderService.OpenPreviewImageStreamAsync(
            userId, versionId, cancellationToken);
        return File(stream, contentType, fileName);
    }

    [HttpGet("/api/v{version:apiVersion}/reconstructions/{versionId:guid}/seamless-image")]
    public async Task<IActionResult> DownloadSeamlessImage(
        Guid versionId,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var (stream, contentType, fileName) = await renderService.OpenSeamlessImageStreamAsync(
            userId, versionId, cancellationToken);
        return File(stream, contentType, fileName);
    }

    [HttpGet("/api/v{version:apiVersion}/reconstructions/{versionId:guid}/assembly-steps")]
    [ProducesResponseType(typeof(IReadOnlyList<AssemblyStepFrameDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<AssemblyStepFrameDto>>> GetAssemblySteps(
        Guid versionId,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await renderService.GetAssemblyStepsAsync(userId, versionId, cancellationToken));
    }

    [HttpGet("/api/v{version:apiVersion}/reconstructions/{versionId:guid}/assembly-steps/{stepIndex:int}/image")]
    public async Task<IActionResult> DownloadAssemblyStepImage(
        Guid versionId,
        int stepIndex,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var (stream, contentType, fileName) = await renderService.OpenAssemblyStepImageStreamAsync(
            userId, versionId, stepIndex, cancellationToken);
        return File(stream, contentType, fileName);
    }

    [HttpPost("/api/v{version:apiVersion}/reconstructions/{versionId:guid}/manual-save")]
    [ProducesResponseType(typeof(ReconstructionVersionDetailDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ReconstructionVersionDetailDto>> SaveManualVersion(
        Guid versionId,
        [FromBody] SaveManualReconstructionRequest request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await editorService.SaveManualVersionAsync(userId, versionId, request, cancellationToken));
    }

    [HttpPost("/api/v{version:apiVersion}/reconstructions/{versionId:guid}/restore")]
    [ProducesResponseType(typeof(ReconstructionVersionDetailDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ReconstructionVersionDetailDto>> RestoreVersion(
        Guid versionId,
        [FromBody] RestoreVersionRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await editorService.RestoreVersionAsync(
            userId, versionId, request ?? new RestoreVersionRequest(), cancellationToken));
    }

    [HttpGet("/api/v{version:apiVersion}/reconstructions/{versionId:guid}/compare/{otherVersionId:guid}")]
    [ProducesResponseType(typeof(ReconstructionVersionDiffDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ReconstructionVersionDiffDto>> CompareVersions(
        Guid versionId,
        Guid otherVersionId,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await editorService.CompareVersionsAsync(userId, versionId, otherVersionId, cancellationToken));
    }

    [HttpPost("/api/v{version:apiVersion}/reconstructions/{versionId:guid}/fragments/{fragmentId:guid}/review")]
    [ProducesResponseType(typeof(ReconstructionVersionDetailDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ReconstructionVersionDetailDto>> ReviewFragmentPlacement(
        Guid versionId,
        Guid fragmentId,
        [FromBody] MarkPlacementReviewedRequest request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await editorService.ReviewFragmentPlacementAsync(userId, versionId, fragmentId, request, cancellationToken));
    }
}
