using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.Common;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Enums;

namespace PaperRebuild.Api.Controllers;

[ApiController]
[Authorize]
[ApiVersion("1.0")]
public sealed class UploadsController(
    ICurrentUserService currentUserService,
    IUploadService uploadService,
    IPreprocessingService preprocessingService) : ControllerBase
{
    [HttpPost("/api/v{version:apiVersion}/projects/{projectId:guid}/uploads")]
    [RequestFormLimits(MultipartBodyLengthLimit = 524_288_000, ValueCountLimit = 1000)]
    [RequestSizeLimit(524_288_000)]
    [ProducesResponseType(typeof(BatchUploadResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<BatchUploadResponse>> UploadBatch(
        Guid projectId,
        [FromForm] List<IFormFile> files,
        [FromForm] UploadType uploadType = UploadType.Individual,
        [FromForm] Guid? pageId = null,
        [FromForm] string? idempotencyKey = null,
        [FromForm] bool allowDuplicates = false,
        CancellationToken cancellationToken = default)
    {
        var userId = currentUserService.GetRequiredUserId();
        var effectiveKey = string.IsNullOrWhiteSpace(idempotencyKey)
            ? Request.Headers["Idempotency-Key"].FirstOrDefault()
            : idempotencyKey;

        var inputFiles = files
            .Select(f => new UploadInputFile(f.FileName, f.ContentType, f.Length, () => f.OpenReadStream()))
            .ToList();

        var result = await uploadService.UploadBatchAsync(
            userId,
            projectId,
            inputFiles,
            uploadType,
            pageId,
            effectiveKey,
            allowDuplicates,
            cancellationToken);

        return StatusCode(StatusCodes.Status201Created, result);
    }

    [HttpGet("/api/v{version:apiVersion}/projects/{projectId:guid}/uploads")]
    [ProducesResponseType(typeof(PagedResult<UploadDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<UploadDto>>> ListByProject(
        Guid projectId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] Guid? pageId = null,
        [FromQuery] UploadType? uploadType = null,
        [FromQuery] bool includeReplaced = false,
        [FromQuery] SortDirection sortDirection = SortDirection.Desc,
        CancellationToken cancellationToken = default)
    {
        var userId = currentUserService.GetRequiredUserId();
        var query = new UploadListQuery(page, pageSize, pageId, uploadType, includeReplaced, sortDirection);
        return Ok(await uploadService.ListByProjectAsync(userId, projectId, query, cancellationToken));
    }

    [HttpGet("/api/v{version:apiVersion}/uploads/{uploadId:guid}")]
    [ProducesResponseType(typeof(UploadDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<UploadDto>> GetById(Guid uploadId, CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await uploadService.GetByIdAsync(userId, uploadId, cancellationToken));
    }

    [HttpPatch("/api/v{version:apiVersion}/uploads/{uploadId:guid}")]
    [ProducesResponseType(typeof(UploadDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<UploadDto>> Update(
        Guid uploadId,
        [FromBody] UpdateUploadRequest request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await uploadService.UpdateAsync(userId, uploadId, request, cancellationToken));
    }

    [HttpPost("/api/v{version:apiVersion}/uploads/{uploadId:guid}/replace")]
    [RequestFormLimits(MultipartBodyLengthLimit = 104_857_600)]
    [RequestSizeLimit(104_857_600)]
    [ProducesResponseType(typeof(UploadDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<UploadDto>> Replace(
        Guid uploadId,
        [FromForm] IFormFile file,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var input = new UploadInputFile(file.FileName, file.ContentType, file.Length, () => file.OpenReadStream());
        var replaced = await uploadService.ReplaceAsync(userId, uploadId, input, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, replaced);
    }

    [HttpDelete("/api/v{version:apiVersion}/uploads/{uploadId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete(Guid uploadId, CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        await uploadService.DeleteAsync(userId, uploadId, cancellationToken);
        return NoContent();
    }

    [HttpGet("/api/v{version:apiVersion}/uploads/{uploadId:guid}/signed-url")]
    [ProducesResponseType(typeof(SignedUrlResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<SignedUrlResponse>> GetSignedUrl(
        Guid uploadId,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await uploadService.GetSignedReadUrlAsync(userId, uploadId, cancellationToken));
    }

    [HttpGet("/api/v{version:apiVersion}/uploads/{uploadId:guid}/content")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetContent(
        Guid uploadId,
        [FromQuery] bool workingCopy = true,
        CancellationToken cancellationToken = default)
    {
        var userId = currentUserService.GetRequiredUserId();
        var (stream, contentType, _) = await uploadService.OpenContentStreamAsync(userId, uploadId, workingCopy, cancellationToken);
        return File(stream, contentType);
    }

    [HttpPost("/api/v{version:apiVersion}/uploads/maintenance/cleanup-abandoned")]
    [ProducesResponseType(typeof(MultipartCleanupResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<MultipartCleanupResponse>> CleanupAbandoned(CancellationToken cancellationToken)
    {
        return Ok(await uploadService.CleanupAbandonedUploadsAsync(cancellationToken));
    }

    [HttpPost("/api/v{version:apiVersion}/uploads/{uploadId:guid}/preprocess")]
    [ProducesResponseType(typeof(UploadQualityReportDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<UploadQualityReportDto>> PreprocessUpload(
        Guid uploadId,
        [FromBody] PreprocessUploadRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        var userId = currentUserService.GetRequiredUserId();
        var result = await preprocessingService.AnalyzeUploadAsync(
            userId,
            uploadId,
            request ?? new PreprocessUploadRequest(),
            cancellationToken);
        return Ok(result);
    }

    [HttpPost("/api/v{version:apiVersion}/projects/{projectId:guid}/preprocess")]
    [ProducesResponseType(typeof(BatchPreprocessResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<BatchPreprocessResponse>> PreprocessProject(
        Guid projectId,
        [FromBody] PreprocessUploadRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        var userId = currentUserService.GetRequiredUserId();
        var result = await preprocessingService.AnalyzeProjectAsync(
            userId,
            projectId,
            request ?? new PreprocessUploadRequest(),
            cancellationToken);
        return Ok(result);
    }

    [HttpGet("/api/v{version:apiVersion}/uploads/{uploadId:guid}/quality")]
    [ProducesResponseType(typeof(UploadQualityReportDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<UploadQualityReportDto>> GetQualityReport(
        Guid uploadId,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await preprocessingService.GetQualityReportAsync(userId, uploadId, cancellationToken));
    }

    [HttpGet("/api/v{version:apiVersion}/uploads/{uploadId:guid}/thumbnail")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetThumbnail(
        Guid uploadId,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var (stream, contentType, _) = await preprocessingService.OpenDerivedAssetStreamAsync(
            userId, uploadId, "thumbnail", cancellationToken);
        return File(stream, contentType);
    }

    [HttpGet("/api/v{version:apiVersion}/uploads/{uploadId:guid}/preview")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPreview(
        Guid uploadId,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var (stream, contentType, _) = await preprocessingService.OpenDerivedAssetStreamAsync(
            userId, uploadId, "preview", cancellationToken);
        return File(stream, contentType);
    }
}
