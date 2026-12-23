using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.DTOs;

namespace PaperRebuild.Api.Controllers;

[ApiController]
[Authorize]
[ApiVersion("1.0")]
public sealed class EnhancementExportController(
    ICurrentUserService currentUserService,
    IEnhancementService enhancementService,
    IExportService exportService) : ControllerBase
{
    [HttpPost("/api/v{version:apiVersion}/reconstructions/{versionId:guid}/enhance")]
    [ProducesResponseType(typeof(EnhancedVersionResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<EnhancedVersionResponse>> EnhanceVersion(
        Guid versionId,
        [FromBody] EnhanceVersionRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await enhancementService.EnhanceVersionAsync(
            userId, versionId, request ?? new EnhanceVersionRequest(), cancellationToken));
    }

    [HttpGet("/api/v{version:apiVersion}/reconstructions/{versionId:guid}/enhanced-image")]
    public async Task<IActionResult> DownloadEnhancedImage(
        Guid versionId,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var (stream, contentType, fileName) = await enhancementService.OpenEnhancedImageStreamAsync(
            userId, versionId, cancellationToken);
        return File(stream, contentType, fileName);
    }

    [HttpGet("/api/v{version:apiVersion}/reconstructions/{versionId:guid}/ai-fill-image")]
    public async Task<IActionResult> DownloadAiFillImage(
        Guid versionId,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var (stream, contentType, fileName) = await enhancementService.OpenAiFillImageStreamAsync(
            userId, versionId, cancellationToken);
        return File(stream, contentType, fileName);
    }

    [HttpPost("/api/v{version:apiVersion}/projects/{projectId:guid}/exports")]
    [ProducesResponseType(typeof(ExportedFileDetailDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<ExportedFileDetailDto>> CreateExport(
        Guid projectId,
        [FromBody] CreateExportRequest request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var result = await exportService.CreateExportAsync(userId, projectId, request, cancellationToken);
        return CreatedAtAction(nameof(GetExport), new { exportId = result.Id, version = "1.0" }, result);
    }

    [HttpGet("/api/v{version:apiVersion}/projects/{projectId:guid}/exports")]
    [ProducesResponseType(typeof(IReadOnlyList<ExportedFileDetailDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ExportedFileDetailDto>>> ListExports(
        Guid projectId,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await exportService.ListProjectExportsAsync(userId, projectId, cancellationToken));
    }

    [HttpGet("/api/v{version:apiVersion}/exports/{exportId:guid}")]
    [ProducesResponseType(typeof(ExportedFileDetailDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ExportedFileDetailDto>> GetExport(
        Guid exportId,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await exportService.GetExportDetailAsync(userId, exportId, cancellationToken));
    }

    [HttpPost("/api/v{version:apiVersion}/exports/{exportId:guid}/retry")]
    [ProducesResponseType(typeof(ExportedFileDetailDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ExportedFileDetailDto>> RetryExport(
        Guid exportId,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await exportService.RetryExportAsync(userId, exportId, cancellationToken));
    }

    [HttpGet("/api/v{version:apiVersion}/exports/{exportId:guid}/download")]
    public async Task<IActionResult> DownloadExport(
        Guid exportId,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var (stream, contentType, fileName) = await exportService.OpenExportDownloadStreamAsync(
            userId, exportId, cancellationToken);
        return File(stream, contentType, fileName);
    }
}
