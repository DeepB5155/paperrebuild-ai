using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.DTOs;

namespace PaperRebuild.Api.Controllers;

[ApiController]
[Authorize]
[ApiVersion("1.0")]
public sealed class FeaturesController(
    ICurrentUserService currentUserService,
    IFeatureExtractionService featureService) : ControllerBase
{
    [HttpPost("/api/v{version:apiVersion}/fragments/{fragmentId:guid}/extract-features")]
    [ProducesResponseType(typeof(FragmentFeatureDetailDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<FragmentFeatureDetailDto>> ExtractForFragment(
        Guid fragmentId,
        [FromBody] ExtractFeaturesRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await featureService.ExtractForFragmentAsync(
            userId, fragmentId, request ?? new ExtractFeaturesRequest(), cancellationToken));
    }

    [HttpPost("/api/v{version:apiVersion}/pages/{pageId:guid}/extract-features")]
    [ProducesResponseType(typeof(ExtractPageFeaturesResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<ExtractPageFeaturesResponse>> ExtractForPage(
        Guid pageId,
        [FromBody] ExtractFeaturesRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await featureService.ExtractForPageAsync(
            userId, pageId, request ?? new ExtractFeaturesRequest(), cancellationToken));
    }

    [HttpGet("/api/v{version:apiVersion}/fragments/{fragmentId:guid}/features")]
    [ProducesResponseType(typeof(FragmentFeatureDetailDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<FragmentFeatureDetailDto>> GetFragmentFeatures(
        Guid fragmentId,
        [FromQuery] string? version = null,
        CancellationToken cancellationToken = default)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await featureService.GetFragmentFeaturesAsync(userId, fragmentId, version, cancellationToken));
    }

    [HttpGet("/api/v{version:apiVersion}/pages/{pageId:guid}/features")]
    [ProducesResponseType(typeof(IReadOnlyList<FragmentFeatureDetailDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<FragmentFeatureDetailDto>>> ListPageFeatures(
        Guid pageId,
        [FromQuery] string? version = null,
        CancellationToken cancellationToken = default)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await featureService.ListPageFeaturesAsync(userId, pageId, version, cancellationToken));
    }

    [HttpGet("/api/v{version:apiVersion}/fragments/{fragmentId:guid}/features/debug-image")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetDebugImage(
        Guid fragmentId,
        [FromQuery] string? version = null,
        CancellationToken cancellationToken = default)
    {
        var userId = currentUserService.GetRequiredUserId();
        var (stream, contentType, _) = await featureService.OpenDebugOverlayStreamAsync(
            userId, fragmentId, version, cancellationToken);
        return File(stream, contentType);
    }
}
