using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.DTOs;

namespace PaperRebuild.Api.Controllers;

[ApiController]
[Authorize]
[ApiVersion("1.0")]
public sealed class DeveloperComplianceController(
    ICurrentUserService currentUserService,
    IExternalApiKeyService apiKeyService,
    IComplianceService complianceService) : ControllerBase
{
    [HttpGet("/api/v{version:apiVersion}/api-keys")]
    [ProducesResponseType(typeof(IReadOnlyList<ExternalApiKeyDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ExternalApiKeyDto>>> ListApiKeys(CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await apiKeyService.ListKeysAsync(userId, cancellationToken));
    }

    [HttpPost("/api/v{version:apiVersion}/api-keys")]
    [ProducesResponseType(typeof(CreateApiKeyResponse), StatusCodes.Status201Created)]
    public async Task<ActionResult<CreateApiKeyResponse>> CreateApiKey(
        [FromBody] CreateApiKeyRequest request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var created = await apiKeyService.CreateKeyAsync(userId, request, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, created);
    }

    [HttpDelete("/api/v{version:apiVersion}/api-keys/{keyId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RevokeApiKey(Guid keyId, CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        await apiKeyService.RevokeKeyAsync(userId, keyId, cancellationToken);
        return NoContent();
    }

    [AllowAnonymous]
    [HttpGet("/api/v{version:apiVersion}/developer/docs")]
    [ProducesResponseType(typeof(ApiDocsSummaryDto), StatusCodes.Status200OK)]
    public ActionResult<ApiDocsSummaryDto> GetDeveloperDocs()
        => Ok(apiKeyService.GetDeveloperDocs());

    [HttpGet("/api/v{version:apiVersion}/compliance/data-export")]
    [ProducesResponseType(typeof(ComplianceDataExportDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ComplianceDataExportDto>> ExportPersonalData(CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await complianceService.ExportPersonalDataAsync(userId, cancellationToken));
    }

    [HttpPost("/api/v{version:apiVersion}/compliance/delete-account")]
    [ProducesResponseType(typeof(AccountDeletionReceiptDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<AccountDeletionReceiptDto>> DeleteAccount(
        [FromBody] DeleteAccountRequest request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await complianceService.DeleteAccountAsync(userId, request, cancellationToken));
    }
}
