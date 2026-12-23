using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Entities;
using PaperRebuild.Domain.Exceptions;
using PaperRebuild.Infrastructure.Auth;
using PaperRebuild.Infrastructure.Persistence;
using PaperRebuild.Infrastructure.Reconstruction;

namespace PaperRebuild.Infrastructure.Commercial;

public sealed class TeamCollaborationService(
    PaperRebuildDbContext dbContext,
    IResourceOwnershipService ownershipService,
    IJwtTokenService tokenService,
    ICorrelationIdAccessor correlationIdAccessor,
    TimeProvider timeProvider) : ITeamCollaborationService
{
    private static readonly HashSet<string> ValidTeamRoles = new(StringComparer.Ordinal)
    {
        "Owner", "Admin", "Reviewer", "Editor", "Viewer"
    };

    private static readonly HashSet<string> ValidReviewStatuses = new(StringComparer.Ordinal)
    {
        "Pending", "InReview", "Approved", "ChangesRequested"
    };

    private static readonly JsonSerializerOptions CamelJson = ReconstructionVersionMapper.CamelJson;

    public async Task<IReadOnlyList<TeamWorkspaceDto>> ListWorkspacesAsync(Guid userId, CancellationToken cancellationToken)
    {
        var workspaces = await dbContext.TeamWorkspaces
            .AsNoTracking()
            .Include(w => w.Members)
            .ThenInclude(m => m.User)
            .Include(w => w.Invitations)
            .Where(w => w.Members.Any(m => m.UserId == userId))
            .OrderBy(w => w.Name)
            .ToListAsync(cancellationToken);

        return workspaces.Select(w => MapWorkspaceDto(w, userId)).ToList();
    }

    public async Task<TeamWorkspaceDto> CreateWorkspaceAsync(
        Guid userId,
        CreateWorkspaceRequest request,
        CancellationToken cancellationToken)
    {
        var cleanName = (request.Name ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(cleanName) || cleanName.Length < 2)
        {
            throw new DomainValidationException("Workspace name must be at least 2 characters.");
        }

        var now = timeProvider.GetUtcNow();
        var slugBase = new string(cleanName.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
        if (string.IsNullOrWhiteSpace(slugBase)) slugBase = "workspace";
        var slug = $"{slugBase}-{Guid.NewGuid().ToString("N")[..6]}";

        var user = await dbContext.Users.AsNoTracking().SingleAsync(u => u.Id == userId, cancellationToken);

        var ws = new TeamWorkspace
        {
            Id = Guid.NewGuid(),
            Name = cleanName,
            Slug = slug,
            OwnerUserId = userId,
            CreatedAt = now,
            UpdatedAt = now
        };
        var ownerMember = new TeamMember
        {
            Id = Guid.NewGuid(),
            WorkspaceId = ws.Id,
            UserId = userId,
            Role = "Owner",
            JoinedAt = now
        };
        ws.Members.Add(ownerMember);

        dbContext.TeamWorkspaces.Add(ws);
        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Action = "team.workspace_created",
            EntityType = "team_workspace",
            EntityId = ws.Id,
            MetadataJson = JsonSerializer.Serialize(new { ws.Name, ws.Slug }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        ownerMember.User = user;
        return MapWorkspaceDto(ws, userId);
    }

    public async Task<TeamInvitationDto> InviteMemberAsync(
        Guid userId,
        Guid workspaceId,
        InviteTeamMemberRequest request,
        CancellationToken cancellationToken)
    {
        var ws = await dbContext.TeamWorkspaces
            .Include(w => w.Members)
            .Include(w => w.Invitations)
            .SingleOrDefaultAsync(w => w.Id == workspaceId, cancellationToken)
            ?? throw new NotFoundException("TeamWorkspace", workspaceId);

        var actor = ws.Members.FirstOrDefault(m => m.UserId == userId)
            ?? throw new ForbiddenException("You do not belong to this workspace.");

        if (actor.Role is not ("Owner" or "Admin"))
        {
            throw new ForbiddenException("Only workspace Owners or Admins can invite new members.");
        }

        var role = NormalizeRole(request.Role);
        var email = (request.Email ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(email) || !email.Contains('@'))
        {
            throw new DomainValidationException("A valid email address is required for team invitations.");
        }

        var rawToken = tokenService.CreateOpaqueToken();
        var tokenHash = tokenService.HashToken(rawToken);
        var now = timeProvider.GetUtcNow();

        var invite = new TeamInvitation
        {
            Id = Guid.NewGuid(),
            WorkspaceId = workspaceId,
            InvitedEmail = email,
            Role = role,
            TokenHash = tokenHash,
            InvitedByUserId = userId,
            Status = "Pending",
            ExpiresAt = now.AddDays(7),
            CreatedAt = now
        };
        dbContext.TeamInvitations.Add(invite);

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Action = "team.invitation_sent",
            EntityType = "team_invitation",
            EntityId = invite.Id,
            MetadataJson = JsonSerializer.Serialize(new { workspaceId, email, role }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        return new TeamInvitationDto(
            invite.Id,
            ws.Id,
            ws.Name,
            invite.InvitedEmail,
            invite.Role,
            invite.Status,
            invite.ExpiresAt,
            invite.CreatedAt,
            rawToken);
    }

    public async Task<TeamWorkspaceDto> AcceptInvitationAsync(
        Guid userId,
        AcceptInvitationRequest request,
        CancellationToken cancellationToken)
    {
        var rawToken = (request.Token ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(rawToken))
        {
            throw new DomainValidationException("Invitation token is required.");
        }

        var tokenHash = tokenService.HashToken(rawToken);
        var invite = await dbContext.TeamInvitations
            .Include(i => i.Workspace)
            .ThenInclude(w => w.Members)
            .ThenInclude(m => m.User)
            .Include(i => i.Workspace)
            .ThenInclude(w => w.Invitations)
            .SingleOrDefaultAsync(i => i.TokenHash == tokenHash, cancellationToken)
            ?? throw new NotFoundException("TeamInvitation", rawToken);

        var now = timeProvider.GetUtcNow();
        if (invite.Status != "Pending" || invite.ExpiresAt <= now)
        {
            throw new DomainValidationException("This team invitation is no longer valid or has expired.");
        }

        var user = await dbContext.Users.SingleAsync(u => u.Id == userId, cancellationToken);
        if (!string.Equals(user.Email, invite.InvitedEmail, StringComparison.OrdinalIgnoreCase))
        {
            throw new ForbiddenException("This invitation was issued for a different email address.");
        }

        if (!invite.Workspace.Members.Any(m => m.UserId == userId))
        {
            var newMember = new TeamMember
            {
                Id = Guid.NewGuid(),
                WorkspaceId = invite.WorkspaceId,
                UserId = userId,
                Role = invite.Role,
                JoinedAt = now,
                User = user
            };
            dbContext.TeamMembers.Add(newMember);
            invite.Workspace.Members.Add(newMember);
        }

        invite.Status = "Accepted";
        invite.AcceptedAt = now;

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Action = "team.invitation_accepted",
            EntityType = "team_workspace",
            EntityId = invite.WorkspaceId,
            MetadataJson = JsonSerializer.Serialize(new { invite.Id, invite.Role }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        return MapWorkspaceDto(invite.Workspace, userId);
    }

    public async Task<TeamMemberDto> UpdateMemberRoleAsync(
        Guid userId,
        Guid workspaceId,
        Guid memberUserId,
        UpdateMemberRoleRequest request,
        CancellationToken cancellationToken)
    {
        var ws = await dbContext.TeamWorkspaces
            .Include(w => w.Members)
            .ThenInclude(m => m.User)
            .SingleOrDefaultAsync(w => w.Id == workspaceId, cancellationToken)
            ?? throw new NotFoundException("TeamWorkspace", workspaceId);

        var actor = ws.Members.FirstOrDefault(m => m.UserId == userId)
            ?? throw new ForbiddenException("You do not belong to this workspace.");

        if (actor.Role is not ("Owner" or "Admin"))
        {
            throw new ForbiddenException("Only workspace Owners or Admins can modify team roles.");
        }

        var target = ws.Members.FirstOrDefault(m => m.UserId == memberUserId)
            ?? throw new NotFoundException("TeamMember", memberUserId);

        var newRole = NormalizeRole(request.Role);
        if (target.Role == "Owner" && newRole != "Owner" && ws.Members.Count(m => m.Role == "Owner") <= 1)
        {
            throw new DomainValidationException("Cannot demote the sole Owner of a workspace.");
        }

        target.Role = newRole;
        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Action = "team.member_role_updated",
            EntityType = "team_member",
            EntityId = target.Id,
            MetadataJson = JsonSerializer.Serialize(new { workspaceId, memberUserId, newRole }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = timeProvider.GetUtcNow()
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        return new TeamMemberDto(target.Id, target.UserId, target.User.Email, target.User.DisplayName, target.Role, target.JoinedAt);
    }

    public async Task<IReadOnlyList<ProjectShareDto>> ListProjectSharesAsync(
        Guid userId,
        Guid projectId,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureProjectReadAccessAsync(projectId, userId, cancellationToken);

        return await dbContext.ProjectShares
            .AsNoTracking()
            .Include(ps => ps.Workspace)
            .Where(ps => ps.ProjectId == projectId)
            .OrderBy(ps => ps.CreatedAt)
            .Select(ps => new ProjectShareDto(ps.Id, ps.ProjectId, ps.WorkspaceId, ps.Workspace.Name, ps.MinimumRole, ps.CreatedAt))
            .ToListAsync(cancellationToken);
    }

    public async Task<ProjectShareDto> ShareProjectAsync(
        Guid userId,
        Guid projectId,
        ShareProjectRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureStrictProjectOwnerAsync(projectId, userId, cancellationToken);

        var ws = await dbContext.TeamWorkspaces
            .Include(w => w.Members)
            .SingleOrDefaultAsync(w => w.Id == request.WorkspaceId, cancellationToken)
            ?? throw new NotFoundException("TeamWorkspace", request.WorkspaceId);

        if (!ws.Members.Any(m => m.UserId == userId))
        {
            throw new ForbiddenException("You must belong to the target workspace to share a project with it.");
        }

        var existing = await dbContext.ProjectShares
            .SingleOrDefaultAsync(ps => ps.ProjectId == projectId && ps.WorkspaceId == request.WorkspaceId, cancellationToken);
        var minRole = NormalizeRole(request.MinimumRole);
        var now = timeProvider.GetUtcNow();

        if (existing is not null)
        {
            existing.MinimumRole = minRole;
            await dbContext.SaveChangesAsync(cancellationToken);
            return new ProjectShareDto(existing.Id, projectId, ws.Id, ws.Name, existing.MinimumRole, existing.CreatedAt);
        }

        var share = new ProjectShare
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            WorkspaceId = ws.Id,
            SharedByUserId = userId,
            MinimumRole = minRole,
            CreatedAt = now
        };
        dbContext.ProjectShares.Add(share);
        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = projectId,
            Action = "team.project_shared",
            EntityType = "project_share",
            EntityId = share.Id,
            MetadataJson = JsonSerializer.Serialize(new { workspaceId = ws.Id, minRole }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        return new ProjectShareDto(share.Id, projectId, ws.Id, ws.Name, share.MinimumRole, now);
    }

    public async Task UnshareProjectAsync(
        Guid userId,
        Guid projectId,
        Guid workspaceId,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureStrictProjectOwnerAsync(projectId, userId, cancellationToken);

        var share = await dbContext.ProjectShares
            .SingleOrDefaultAsync(ps => ps.ProjectId == projectId && ps.WorkspaceId == workspaceId, cancellationToken)
            ?? throw new NotFoundException("ProjectShare", workspaceId);

        dbContext.ProjectShares.Remove(share);
        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = projectId,
            Action = "team.project_unshared",
            EntityType = "project_share",
            EntityId = share.Id,
            MetadataJson = JsonSerializer.Serialize(new { workspaceId }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = timeProvider.GetUtcNow()
        });
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ReviewAssignmentDto>> ListReviewAssignmentsAsync(
        Guid userId,
        Guid projectId,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureProjectReadAccessAsync(projectId, userId, cancellationToken);

        var items = await dbContext.ReviewAssignments
            .AsNoTracking()
            .Include(r => r.AssigneeUser)
            .Where(r => r.ProjectId == projectId)
            .OrderByDescending(r => r.CreatedAt)
            .ToListAsync(cancellationToken);

        return items.Select(MapReviewDto).ToList();
    }

    public async Task<ReviewAssignmentDto> CreateReviewAssignmentAsync(
        Guid userId,
        Guid projectId,
        CreateReviewAssignmentRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureProjectOwnerAsync(projectId, userId, cancellationToken);

        var cleanTitle = (request.Title ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(cleanTitle))
        {
            throw new DomainValidationException("Review assignment title is required.");
        }

        // Assignee must be project owner or member of a workspace this project is shared with
        await ownershipService.EnsureProjectReadAccessAsync(projectId, request.AssigneeUserId, cancellationToken);

        var assignee = await dbContext.Users.AsNoTracking().SingleAsync(u => u.Id == request.AssigneeUserId, cancellationToken);
        var now = timeProvider.GetUtcNow();

        var assignment = new ReviewAssignment
        {
            Id = Guid.NewGuid(),
            ProjectId = projectId,
            PageId = request.PageId,
            AssigneeUserId = request.AssigneeUserId,
            AssignedByUserId = userId,
            Title = cleanTitle,
            Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(),
            Status = "Pending",
            DueAt = request.DueAt,
            CreatedAt = now,
            UpdatedAt = now
        };
        dbContext.ReviewAssignments.Add(assignment);
        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = projectId,
            Action = "review.assignment_created",
            EntityType = "review_assignment",
            EntityId = assignment.Id,
            MetadataJson = JsonSerializer.Serialize(new { assigneeUserId = request.AssigneeUserId, cleanTitle }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        assignment.AssigneeUser = assignee;
        return MapReviewDto(assignment);
    }

    public async Task<ReviewAssignmentDto> UpdateReviewStatusAsync(
        Guid userId,
        Guid projectId,
        Guid assignmentId,
        UpdateReviewStatusRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureProjectOwnerAsync(projectId, userId, cancellationToken);

        if (!ValidReviewStatuses.Contains(request.Status))
        {
            throw new DomainValidationException($"Invalid review status '{request.Status}'.");
        }

        var assignment = await dbContext.ReviewAssignments
            .Include(r => r.AssigneeUser)
            .SingleOrDefaultAsync(r => r.Id == assignmentId && r.ProjectId == projectId, cancellationToken)
            ?? throw new NotFoundException("ReviewAssignment", assignmentId);

        var now = timeProvider.GetUtcNow();
        assignment.Status = request.Status;
        assignment.DecisionNote = string.IsNullOrWhiteSpace(request.DecisionNote) ? assignment.DecisionNote : request.DecisionNote.Trim();
        assignment.ReviewedAt = request.Status is "Approved" or "ChangesRequested" ? now : assignment.ReviewedAt;
        assignment.UpdatedAt = now;

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = projectId,
            Action = "review.status_updated",
            EntityType = "review_assignment",
            EntityId = assignment.Id,
            MetadataJson = JsonSerializer.Serialize(new { assignment.Status, assignment.DecisionNote }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        return MapReviewDto(assignment);
    }

    private static string NormalizeRole(string? role)
    {
        var candidate = (role ?? "Viewer").Trim();
        if (!ValidTeamRoles.Contains(candidate))
        {
            throw new DomainValidationException($"Unsupported team role '{role}'.");
        }
        return candidate;
    }

    private static TeamWorkspaceDto MapWorkspaceDto(TeamWorkspace ws, Guid currentUserId)
    {
        var myRole = ws.Members.FirstOrDefault(m => m.UserId == currentUserId)?.Role ?? "Viewer";
        return new TeamWorkspaceDto(
            ws.Id,
            ws.Name,
            ws.Slug,
            ws.OwnerUserId,
            myRole,
            ws.Members.OrderBy(m => m.JoinedAt)
                .Select(m => new TeamMemberDto(m.Id, m.UserId, m.User.Email, m.User.DisplayName, m.Role, m.JoinedAt))
                .ToList(),
            ws.Invitations.Where(i => i.Status == "Pending")
                .OrderByDescending(i => i.CreatedAt)
                .Select(i => new TeamInvitationDto(i.Id, ws.Id, ws.Name, i.InvitedEmail, i.Role, i.Status, i.ExpiresAt, i.CreatedAt))
                .ToList(),
            ws.CreatedAt);
    }

    private static ReviewAssignmentDto MapReviewDto(ReviewAssignment r) => new(
        r.Id,
        r.ProjectId,
        r.PageId,
        r.AssigneeUserId,
        r.AssigneeUser.Email,
        r.AssignedByUserId,
        r.Title,
        r.Notes,
        r.Status,
        r.DecisionNote,
        r.DueAt,
        r.ReviewedAt,
        r.CreatedAt,
        r.UpdatedAt);
}
