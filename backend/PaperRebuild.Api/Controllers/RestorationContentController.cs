using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.DTOs;

namespace PaperRebuild.Api.Controllers;

[ApiController]
[Authorize]
[ApiVersion("1.0")]
public sealed class RestorationContentController(
    ICurrentUserService currentUserService,
    IRestorationContentService restorationContentService) : ControllerBase
{
    [HttpPost("/api/v{version:apiVersion}/projects/{projectId:guid}/pages/{pageId:guid}/content-intelligence")]
    [ProducesResponseType(typeof(ContentIntelligenceDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ContentIntelligenceDto>> AnalyzePageContent(
        Guid projectId,
        Guid pageId,
        [FromBody] AnalyzePageContentRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await restorationContentService.AnalyzePageContentAsync(
            userId,
            projectId,
            pageId,
            request ?? new AnalyzePageContentRequest(),
            cancellationToken));
    }

    [HttpPost("/api/v{version:apiVersion}/reconstructions/{versionId:guid}/restore-derivative")]
    [ProducesResponseType(typeof(RestoredVersionResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<RestoredVersionResponse>> ApplyOptInRestoration(
        Guid versionId,
        [FromBody] ApplyRestorationRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await restorationContentService.ApplyOptInRestorationAsync(
            userId,
            versionId,
            request ?? new ApplyRestorationRequest(),
            cancellationToken));
    }

    [HttpGet("/api/v{version:apiVersion}/reconstructions/{versionId:guid}/restoration-image")]
    public async Task<IActionResult> DownloadRestorationImage(
        Guid versionId,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var (stream, contentType, fileName) = await restorationContentService.OpenRestorationImageStreamAsync(
            userId, versionId, cancellationToken);
        return File(stream, contentType, fileName);
    }

    [HttpGet("/api/v{version:apiVersion}/reconstructions/{versionId:guid}/restoration-mask")]
    public async Task<IActionResult> DownloadRestorationMask(
        Guid versionId,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var (stream, contentType, fileName) = await restorationContentService.OpenRestorationMaskStreamAsync(
            userId, versionId, cancellationToken);
        return File(stream, contentType, fileName);
    }

    [HttpGet("/api/v{version:apiVersion}/system/ocr-language-evaluation")]
    [ProducesResponseType(typeof(OcrLanguageEvaluationReportDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<OcrLanguageEvaluationReportDto>> GetOcrLanguageEvaluation(
        CancellationToken cancellationToken) =>
        Ok(await restorationContentService.GetOcrLanguageEvaluationAsync(cancellationToken));
}
