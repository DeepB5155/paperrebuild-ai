using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.DTOs;

namespace PaperRebuild.Api.Controllers;

[ApiController]
[Authorize]
[ApiVersion("1.0")]
public sealed class DocumentIntelligenceController(
    ICurrentUserService currentUserService,
    IDocumentIntelligenceService intelligenceService) : ControllerBase
{
    [HttpPost("/api/v{version:apiVersion}/projects/{projectId:guid}/pages/{pageId:guid}/intelligence/extract")]
    [ProducesResponseType(typeof(PageDocumentIntelligenceDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<PageDocumentIntelligenceDto>> ExtractPageIntelligence(
        Guid projectId,
        Guid pageId,
        [FromBody] ExtractPageIntelligenceRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await intelligenceService.ExtractPageAsync(
            userId, projectId, pageId, request ?? new ExtractPageIntelligenceRequest(), cancellationToken));
    }

    [HttpGet("/api/v{version:apiVersion}/projects/{projectId:guid}/intelligence/pages/{pageId:guid}")]
    [ProducesResponseType(typeof(PageDocumentIntelligenceDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<PageDocumentIntelligenceDto>> GetPageIntelligence(
        Guid projectId,
        Guid pageId,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await intelligenceService.GetPageIntelligenceAsync(userId, projectId, pageId, cancellationToken));
    }

    [HttpPatch("/api/v{version:apiVersion}/projects/{projectId:guid}/intelligence/regions/{regionRecordId:guid}/correct")]
    [ProducesResponseType(typeof(PageOcrTextRegionDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<PageOcrTextRegionDto>> CorrectTextRegion(
        Guid projectId,
        Guid regionRecordId,
        [FromBody] CorrectTextRegionRequest request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await intelligenceService.CorrectTextRegionAsync(
            userId, projectId, regionRecordId, request, cancellationToken));
    }

    [HttpGet("/api/v{version:apiVersion}/projects/{projectId:guid}/intelligence/search")]
    [ProducesResponseType(typeof(ProjectSearchResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<ProjectSearchResponse>> SearchProject(
        Guid projectId,
        [FromQuery] string q = "",
        [FromQuery] int limit = 25,
        CancellationToken cancellationToken = default)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await intelligenceService.SearchProjectAsync(userId, projectId, q, limit, cancellationToken));
    }

    [HttpPost("/api/v{version:apiVersion}/projects/{projectId:guid}/intelligence/qa")]
    [ProducesResponseType(typeof(DocumentQaResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<DocumentQaResponse>> AskQuestion(
        Guid projectId,
        [FromBody] AskProjectQuestionRequest request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await intelligenceService.AskQuestionAsync(userId, projectId, request, cancellationToken));
    }

    [HttpPost("/api/v{version:apiVersion}/projects/{projectId:guid}/intelligence/searchable-pdf")]
    [ProducesResponseType(typeof(SearchablePdfResponse), StatusCodes.Status201Created)]
    public async Task<ActionResult<SearchablePdfResponse>> GenerateSearchablePdf(
        Guid projectId,
        [FromBody] GenerateSearchablePdfRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        var userId = currentUserService.GetRequiredUserId();
        var result = await intelligenceService.GenerateSearchablePdfAsync(
            userId, projectId, request ?? new GenerateSearchablePdfRequest(), cancellationToken);
        return StatusCode(StatusCodes.Status201Created, result);
    }

    // Ollama (Option 2) endpoints disabled for now — uncomment to re-enable local offline text recovery:
    /*
    [HttpGet("/api/v{version:apiVersion}/intelligence/local-llm/status")]
    [ProducesResponseType(typeof(LocalLlmStatusResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<LocalLlmStatusResponse>> GetLocalLlmStatus(
        [FromQuery] string? model = null,
        CancellationToken cancellationToken = default)
        => Ok(await intelligenceService.GetLocalLlmStatusAsync(model, cancellationToken));

    [HttpPost("/api/v{version:apiVersion}/projects/{projectId:guid}/pages/{pageId:guid}/intelligence/recover-text")]
    [ProducesResponseType(typeof(LocalTextRecoveryResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<LocalTextRecoveryResponse>> RecoverPageText(
        Guid projectId,
        Guid pageId,
        [FromBody] RecoverTextRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await intelligenceService.RecoverPageTextAsync(
            userId, projectId, pageId, request ?? new RecoverTextRequest(), cancellationToken));
    }
    */
}
