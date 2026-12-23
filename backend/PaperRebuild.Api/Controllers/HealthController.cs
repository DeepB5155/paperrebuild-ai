using Asp.Versioning;
using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.Common;

namespace PaperRebuild.Api.Controllers;

[ApiController]
public sealed class HealthController(
    ISystemStatusService systemStatusService,
    ICorrelationIdAccessor correlationIdAccessor,
    IHostEnvironment environment,
    IValidator<PagedRequest> pagedRequestValidator) : ControllerBase
{
    [ApiVersionNeutral]
    [HttpGet("/health/live")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IActionResult Live()
    {
        return Ok(new
        {
            status = "healthy",
            service = "PaperRebuild.Api",
            version = "0.1.0",
            environment = environment.EnvironmentName,
            correlationId = correlationIdAccessor.CorrelationId,
            timestampUtc = DateTimeOffset.UtcNow
        });
    }

    [ApiVersionNeutral]
    [HttpGet("/health/ready")]
    [ProducesResponseType(typeof(SystemStatusResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(SystemStatusResponse), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Ready(CancellationToken cancellationToken)
    {
        var result = await systemStatusService.CheckReadinessAsync(cancellationToken);
        var statusCode = string.Equals(result.Status, "healthy", StringComparison.OrdinalIgnoreCase)
            ? StatusCodes.Status200OK
            : StatusCodes.Status503ServiceUnavailable;

        return StatusCode(statusCode, result);
    }

    [ApiVersion("1.0")]
    [HttpGet("/api/v{version:apiVersion}/system/status")]
    [ProducesResponseType(typeof(SystemStatusResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<SystemStatusResponse>> SystemStatus(CancellationToken cancellationToken)
    {
        var result = await systemStatusService.CheckReadinessAsync(cancellationToken);
        return Ok(result);
    }

    [ApiVersion("1.0")]
    [HttpGet("/api/v{version:apiVersion}/system/conventions")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Conventions(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? sortBy = null,
        [FromQuery] SortDirection sortDirection = SortDirection.Desc,
        [FromQuery] string? search = null,
        CancellationToken cancellationToken = default)
    {
        var pagedRequest = new PagedRequest(page, pageSize, sortBy, sortDirection, search);
        await pagedRequestValidator.ValidateAndThrowDomainAsync(pagedRequest, cancellationToken);

        return Ok(new
        {
            apiVersion = "v1",
            pagination = pagedRequest,
            maxPageSize = 100,
            supportedPageSizePresets = new[] { "A4", "A3", "Letter", "Custom" },
            correlationId = correlationIdAccessor.CorrelationId
        });
    }
}
