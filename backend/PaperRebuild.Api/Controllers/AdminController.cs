using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.DTOs;

namespace PaperRebuild.Api.Controllers;

[ApiController]
[Authorize]
[ApiVersion("1.0")]
public sealed class AdminController(
    ICurrentUserService currentUserService,
    IAdminGovernanceService adminService,
    IBillingService billingService) : ControllerBase
{
    [Authorize(Roles = "Admin")]
    [HttpGet("/api/v{version:apiVersion}/admin/overview")]
    [ProducesResponseType(typeof(AdminOverviewDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<AdminOverviewDto>> GetOverview(CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await adminService.GetOverviewAsync(userId, cancellationToken));
    }

    [Authorize(Roles = "Admin")]
    [HttpGet("/api/v{version:apiVersion}/admin/users")]
    [ProducesResponseType(typeof(IReadOnlyList<AdminUserSummaryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<AdminUserSummaryDto>>> ListUsers(CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await adminService.ListUsersAsync(userId, cancellationToken));
    }

    [Authorize(Roles = "Admin")]
    [HttpPatch("/api/v{version:apiVersion}/admin/users/{targetUserId:guid}")]
    [ProducesResponseType(typeof(AdminUserSummaryDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<AdminUserSummaryDto>> UpdateUser(
        Guid targetUserId,
        [FromBody] AdminUpdateUserRequest request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await adminService.UpdateUserStatusAsync(userId, targetUserId, request, cancellationToken));
    }

    [Authorize(Roles = "Admin")]
    [HttpGet("/api/v{version:apiVersion}/admin/projects")]
    [ProducesResponseType(typeof(IReadOnlyList<AdminProjectSummaryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<AdminProjectSummaryDto>>> ListProjects(CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await adminService.ListProjectsAsync(userId, cancellationToken));
    }

    [Authorize(Roles = "Admin")]
    [HttpGet("/api/v{version:apiVersion}/admin/jobs")]
    [ProducesResponseType(typeof(IReadOnlyList<AdminJobSummaryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<AdminJobSummaryDto>>> ListJobs(CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await adminService.ListJobsAsync(userId, cancellationToken));
    }

    [Authorize(Roles = "Admin")]
    [HttpGet("/api/v{version:apiVersion}/admin/abuse-reports")]
    [ProducesResponseType(typeof(IReadOnlyList<AbuseReportDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<AbuseReportDto>>> ListAbuseReports(CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await adminService.ListAbuseReportsAsync(userId, cancellationToken));
    }

    [HttpPost("/api/v{version:apiVersion}/abuse-reports")]
    [ProducesResponseType(typeof(AbuseReportDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<AbuseReportDto>> SubmitAbuseReport(
        [FromBody] CreateAbuseReportRequest request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var created = await adminService.CreateAbuseReportAsync(userId, request, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, created);
    }

    [Authorize(Roles = "Admin")]
    [HttpPatch("/api/v{version:apiVersion}/admin/abuse-reports/{reportId:guid}")]
    [ProducesResponseType(typeof(AbuseReportDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<AbuseReportDto>> ResolveAbuseReport(
        Guid reportId,
        [FromBody] ResolveAbuseReportRequest request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await adminService.ResolveAbuseReportAsync(userId, reportId, request, cancellationToken));
    }

    [Authorize(Roles = "Admin")]
    [HttpGet("/api/v{version:apiVersion}/admin/audit-logs")]
    [ProducesResponseType(typeof(IReadOnlyList<AuditLogEntryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<AuditLogEntryDto>>> ListAllAuditLogs(
        [FromQuery] int limit = 100,
        CancellationToken cancellationToken = default)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await adminService.ListAuditLogsAsync(userId, adminScope: true, limit, cancellationToken));
    }

    [Authorize(Roles = "Admin")]
    [HttpGet("/api/v{version:apiVersion}/admin/billing-reconciliation")]
    [ProducesResponseType(typeof(BillingReconciliationReportDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<BillingReconciliationReportDto>> GetPlatformReconciliation(
        CancellationToken cancellationToken)
    {
        _ = currentUserService.GetRequiredUserId();
        return Ok(await billingService.GetReconciliationReportAsync(null, cancellationToken));
    }

    [HttpGet("/api/v{version:apiVersion}/audit-logs")]
    [ProducesResponseType(typeof(IReadOnlyList<AuditLogEntryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<AuditLogEntryDto>>> ListMyAuditLogs(
        [FromQuery] int limit = 50,
        CancellationToken cancellationToken = default)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await adminService.ListAuditLogsAsync(userId, adminScope: false, limit, cancellationToken));
    }

    [HttpGet("/api/v{version:apiVersion}/analytics/usage")]
    [ProducesResponseType(typeof(UsageAnalyticsReportDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<UsageAnalyticsReportDto>> GetMyUsageAnalytics(CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await adminService.GetUsageAnalyticsAsync(userId, cancellationToken));
    }
}
