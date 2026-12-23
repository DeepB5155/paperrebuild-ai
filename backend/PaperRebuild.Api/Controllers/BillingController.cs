using System.Text;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.DTOs;

namespace PaperRebuild.Api.Controllers;

[ApiController]
[Authorize]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/billing")]
public sealed class BillingController(
    ICurrentUserService currentUserService,
    IBillingService billingService) : ControllerBase
{
    [AllowAnonymous]
    [HttpGet("plans")]
    [ProducesResponseType(typeof(IReadOnlyList<PlanCatalogItemDto>), StatusCodes.Status200OK)]
    public ActionResult<IReadOnlyList<PlanCatalogItemDto>> GetPlans()
        => Ok(billingService.GetPlanCatalog());

    [HttpGet("dashboard")]
    [ProducesResponseType(typeof(BillingDashboardDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<BillingDashboardDto>> GetDashboard(CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await billingService.GetBillingDashboardAsync(userId, cancellationToken));
    }

    [HttpPost("checkout")]
    [ProducesResponseType(typeof(CheckoutSessionDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<CheckoutSessionDto>> CreateCheckout(
        [FromBody] CreateCheckoutRequest request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var session = await billingService.CreateCheckoutAsync(userId, request, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, session);
    }

    [AllowAnonymous]
    [HttpPost("webhook")]
    [ProducesResponseType(typeof(BillingWebhookReceiptDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<BillingWebhookReceiptDto>> HandleWebhook(CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(Request.Body, Encoding.UTF8);
        var rawBody = await reader.ReadToEndAsync(cancellationToken);
        var sigHeader = Request.Headers["X-Billing-Signature"].FirstOrDefault()
            ?? Request.Headers["Stripe-Signature"].FirstOrDefault();

        return Ok(await billingService.HandleVerifiedWebhookAsync(rawBody, sigHeader, cancellationToken));
    }

    [HttpGet("reconciliation")]
    [ProducesResponseType(typeof(BillingReconciliationReportDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<BillingReconciliationReportDto>> GetReconciliation(CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await billingService.GetReconciliationReportAsync(userId, cancellationToken));
    }
}
