using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.DTOs;

namespace PaperRebuild.Api.Controllers;

[ApiController]
[Authorize]
[ApiVersion("1.0")]
public sealed class TeamsController(
    ICurrentUserService currentUserService,
    ITeamCollaborationService teamService) : ControllerBase
{
    [HttpGet("/api/v{version:apiVersion}/teams")]
    [ProducesResponseType(typeof(IReadOnlyList<TeamWorkspaceDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<TeamWorkspaceDto>>> ListWorkspaces(CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await teamService.ListWorkspacesAsync(userId, cancellationToken));
    }

    [HttpPost("/api/v{version:apiVersion}/teams")]
    [ProducesResponseType(typeof(TeamWorkspaceDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<TeamWorkspaceDto>> CreateWorkspace(
        [FromBody] CreateWorkspaceRequest request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var created = await teamService.CreateWorkspaceAsync(userId, request, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, created);
    }

    [HttpPost("/api/v{version:apiVersion}/teams/{workspaceId:guid}/invitations")]
    [ProducesResponseType(typeof(TeamInvitationDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<TeamInvitationDto>> InviteMember(
        Guid workspaceId,
        [FromBody] InviteTeamMemberRequest request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var invite = await teamService.InviteMemberAsync(userId, workspaceId, request, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, invite);
    }

    [HttpPost("/api/v{version:apiVersion}/teams/invitations/accept")]
    [ProducesResponseType(typeof(TeamWorkspaceDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<TeamWorkspaceDto>> AcceptInvitation(
        [FromBody] AcceptInvitationRequest request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await teamService.AcceptInvitationAsync(userId, request, cancellationToken));
    }

    [HttpPatch("/api/v{version:apiVersion}/teams/{workspaceId:guid}/members/{memberUserId:guid}/role")]
    [ProducesResponseType(typeof(TeamMemberDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<TeamMemberDto>> UpdateMemberRole(
        Guid workspaceId,
        Guid memberUserId,
        [FromBody] UpdateMemberRoleRequest request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await teamService.UpdateMemberRoleAsync(userId, workspaceId, memberUserId, request, cancellationToken));
    }

    [HttpGet("/api/v{version:apiVersion}/projects/{projectId:guid}/shares")]
    [ProducesResponseType(typeof(IReadOnlyList<ProjectShareDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ProjectShareDto>>> ListProjectShares(
        Guid projectId,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await teamService.ListProjectSharesAsync(userId, projectId, cancellationToken));
    }

    [HttpPost("/api/v{version:apiVersion}/projects/{projectId:guid}/shares")]
    [ProducesResponseType(typeof(ProjectShareDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<ProjectShareDto>> ShareProject(
        Guid projectId,
        [FromBody] ShareProjectRequest request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var share = await teamService.ShareProjectAsync(userId, projectId, request, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, share);
    }

    [HttpDelete("/api/v{version:apiVersion}/projects/{projectId:guid}/shares/{workspaceId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> UnshareProject(
        Guid projectId,
        Guid workspaceId,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        await teamService.UnshareProjectAsync(userId, projectId, workspaceId, cancellationToken);
        return NoContent();
    }

    [HttpGet("/api/v{version:apiVersion}/projects/{projectId:guid}/reviews")]
    [ProducesResponseType(typeof(IReadOnlyList<ReviewAssignmentDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ReviewAssignmentDto>>> ListReviewAssignments(
        Guid projectId,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await teamService.ListReviewAssignmentsAsync(userId, projectId, cancellationToken));
    }

    [HttpPost("/api/v{version:apiVersion}/projects/{projectId:guid}/reviews")]
    [ProducesResponseType(typeof(ReviewAssignmentDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<ReviewAssignmentDto>> CreateReviewAssignment(
        Guid projectId,
        [FromBody] CreateReviewAssignmentRequest request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var assignment = await teamService.CreateReviewAssignmentAsync(userId, projectId, request, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, assignment);
    }

    [HttpPatch("/api/v{version:apiVersion}/projects/{projectId:guid}/reviews/{assignmentId:guid}")]
    [ProducesResponseType(typeof(ReviewAssignmentDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ReviewAssignmentDto>> UpdateReviewStatus(
        Guid projectId,
        Guid assignmentId,
        [FromBody] UpdateReviewStatusRequest request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        return Ok(await teamService.UpdateReviewStatusAsync(userId, projectId, assignmentId, request, cancellationToken));
    }
}
