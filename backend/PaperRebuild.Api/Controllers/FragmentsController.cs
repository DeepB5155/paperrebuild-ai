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
public sealed class FragmentsController(
    ICurrentUserService currentUserService,
    IFragmentService fragmentService) : ControllerBase
{
    [HttpPost("/api/v{version:apiVersion}/pages/{pageId:guid}/detect")]
    [ProducesResponseType(typeof(DetectFragmentsResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<DetectFragmentsResponse>> DetectForPage(
        Guid pageId,
        [FromBody] DetectFragmentsRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await fragmentService.DetectForPageAsync(
            userId, pageId, request ?? new DetectFragmentsRequest(), cancellationToken));
    }

    [HttpPost("/api/v{version:apiVersion}/uploads/{uploadId:guid}/detect")]
    [ProducesResponseType(typeof(DetectFragmentsResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<DetectFragmentsResponse>> DetectForUpload(
        Guid uploadId,
        [FromQuery] Guid? pageId = null,
        [FromBody] DetectFragmentsRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await fragmentService.DetectForUploadAsync(
            userId, uploadId, pageId, request ?? new DetectFragmentsRequest(), cancellationToken));
    }

    [HttpGet("/api/v{version:apiVersion}/pages/{pageId:guid}/fragments")]
    [ProducesResponseType(typeof(PagedResult<FragmentDetailDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<FragmentDetailDto>>> ListByPage(
        Guid pageId,
        [FromQuery] FragmentListQuery query,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await fragmentService.ListByPageAsync(userId, pageId, query, cancellationToken));
    }

    [HttpGet("/api/v{version:apiVersion}/fragments/{fragmentId:guid}")]
    [ProducesResponseType(typeof(FragmentDetailDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<FragmentDetailDto>> GetById(
        Guid fragmentId,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await fragmentService.GetByIdAsync(userId, fragmentId, cancellationToken));
    }

    [HttpGet("/api/v{version:apiVersion}/fragments/{fragmentId:guid}/image")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetImage(Guid fragmentId, CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var (stream, contentType, _) = await fragmentService.OpenAssetStreamAsync(
            userId, fragmentId, "image", cancellationToken);
        return File(stream, contentType);
    }

    [HttpGet("/api/v{version:apiVersion}/fragments/{fragmentId:guid}/mask")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMask(Guid fragmentId, CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var (stream, contentType, _) = await fragmentService.OpenAssetStreamAsync(
            userId, fragmentId, "mask", cancellationToken);
        return File(stream, contentType);
    }

    [HttpGet("/api/v{version:apiVersion}/uploads/{uploadId:guid}/segmentation-preview")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetUploadSegmentationPreview(Guid uploadId, CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var (stream, contentType, _) = await fragmentService.OpenUploadOverlayStreamAsync(
            userId, uploadId, cancellationToken);
        return File(stream, contentType);
    }

    [HttpPatch("/api/v{version:apiVersion}/fragments/{fragmentId:guid}")]
    [ProducesResponseType(typeof(FragmentDetailDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<FragmentDetailDto>> Update(
        Guid fragmentId,
        [FromBody] UpdateFragmentRequest request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await fragmentService.UpdateAsync(userId, fragmentId, request, cancellationToken));
    }

    [HttpPost("/api/v{version:apiVersion}/fragments/{fragmentId:guid}/split")]
    [ProducesResponseType(typeof(IReadOnlyList<FragmentDetailDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<FragmentDetailDto>>> Split(
        Guid fragmentId,
        [FromBody] SplitFragmentRequest request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await fragmentService.SplitAsync(userId, fragmentId, request, cancellationToken));
    }

    [HttpPost("/api/v{version:apiVersion}/pages/{pageId:guid}/fragments/merge")]
    [ProducesResponseType(typeof(FragmentDetailDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<FragmentDetailDto>> Merge(
        Guid pageId,
        [FromBody] MergeFragmentsRequest request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await fragmentService.MergeAsync(userId, pageId, request, cancellationToken));
    }

    [HttpPost("/api/v{version:apiVersion}/pages/{pageId:guid}/fragments/confirm")]
    [ProducesResponseType(typeof(ConfirmFragmentsResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<ConfirmFragmentsResponse>> ConfirmPageFragments(
        Guid pageId,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await fragmentService.ConfirmPageFragmentsAsync(userId, pageId, cancellationToken));
    }

    [HttpDelete("/api/v{version:apiVersion}/fragments/{fragmentId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(Guid fragmentId, CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        await fragmentService.DeleteAsync(userId, fragmentId, cancellationToken);
        return NoContent();
    }
}
