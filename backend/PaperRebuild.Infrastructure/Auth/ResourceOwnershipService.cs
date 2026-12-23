using Microsoft.EntityFrameworkCore;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Domain.Exceptions;
using PaperRebuild.Infrastructure.Persistence;

namespace PaperRebuild.Infrastructure.Auth;

public sealed class ResourceOwnershipService(PaperRebuildDbContext dbContext) : IResourceOwnershipService
{
    public async Task EnsureStrictProjectOwnerAsync(Guid projectId, Guid userId, CancellationToken cancellationToken)
    {
        var ownerId = await dbContext.Projects
            .Where(p => p.Id == projectId)
            .Select(p => (Guid?)p.UserId)
            .SingleOrDefaultAsync(cancellationToken);

        VerifyStrictOwner(ownerId, "Project", projectId, userId);
    }

    public async Task EnsureProjectReadAccessAsync(Guid projectId, Guid userId, CancellationToken cancellationToken)
    {
        await VerifyProjectAccessAsync(projectId, "Project", projectId, userId, writeRequired: false, cancellationToken);
    }

    public async Task EnsureProjectOwnerAsync(Guid projectId, Guid userId, CancellationToken cancellationToken)
    {
        await VerifyProjectAccessAsync(projectId, "Project", projectId, userId, writeRequired: true, cancellationToken);
    }

    public async Task EnsurePageOwnerAsync(Guid pageId, Guid userId, CancellationToken cancellationToken)
    {
        var projectId = await dbContext.DocumentPages
            .Where(p => p.Id == pageId)
            .Select(p => (Guid?)p.ProjectId)
            .SingleOrDefaultAsync(cancellationToken);

        await VerifyProjectAccessAsync(projectId, "DocumentPage", pageId, userId, writeRequired: true, cancellationToken);
    }

    public async Task EnsureUploadOwnerAsync(Guid uploadId, Guid userId, CancellationToken cancellationToken)
    {
        var projectId = await dbContext.Uploads
            .Where(u => u.Id == uploadId)
            .Select(u => (Guid?)u.ProjectId)
            .SingleOrDefaultAsync(cancellationToken);

        await VerifyProjectAccessAsync(projectId, "Upload", uploadId, userId, writeRequired: true, cancellationToken);
    }

    public async Task EnsureFragmentOwnerAsync(Guid fragmentId, Guid userId, CancellationToken cancellationToken)
    {
        var projectId = await dbContext.Fragments
            .Where(f => f.Id == fragmentId)
            .Select(f => (Guid?)f.Page.ProjectId)
            .SingleOrDefaultAsync(cancellationToken);

        await VerifyProjectAccessAsync(projectId, "Fragment", fragmentId, userId, writeRequired: true, cancellationToken);
    }

    public async Task EnsureJobOwnerAsync(Guid jobId, Guid userId, CancellationToken cancellationToken)
    {
        var projectId = await dbContext.ReconstructionJobs
            .Where(j => j.Id == jobId)
            .Select(j => (Guid?)j.Page.ProjectId)
            .SingleOrDefaultAsync(cancellationToken);

        await VerifyProjectAccessAsync(projectId, "ReconstructionJob", jobId, userId, writeRequired: true, cancellationToken);
    }

    public async Task EnsureMatchOwnerAsync(Guid matchId, Guid userId, CancellationToken cancellationToken)
    {
        var projectId = await dbContext.CandidateMatches
            .Where(m => m.Id == matchId)
            .Select(m => (Guid?)m.Job.Page.ProjectId)
            .SingleOrDefaultAsync(cancellationToken);

        await VerifyProjectAccessAsync(projectId, "CandidateMatch", matchId, userId, writeRequired: true, cancellationToken);
    }

    public async Task EnsureVersionOwnerAsync(Guid versionId, Guid userId, CancellationToken cancellationToken)
    {
        var projectId = await dbContext.ReconstructionVersions
            .Where(v => v.Id == versionId)
            .Select(v => (Guid?)v.Job.Page.ProjectId)
            .SingleOrDefaultAsync(cancellationToken);

        await VerifyProjectAccessAsync(projectId, "ReconstructionVersion", versionId, userId, writeRequired: true, cancellationToken);
    }

    public async Task EnsureExportOwnerAsync(Guid exportId, Guid userId, CancellationToken cancellationToken)
    {
        var projectId = await dbContext.ExportedFiles
            .Where(e => e.Id == exportId)
            .Select(e => (Guid?)e.ProjectId)
            .SingleOrDefaultAsync(cancellationToken);

        await VerifyProjectAccessAsync(projectId, "ExportedFile", exportId, userId, writeRequired: false, cancellationToken);
    }

    private async Task VerifyProjectAccessAsync(
        Guid? projectId,
        string resourceName,
        Guid resourceId,
        Guid userId,
        bool writeRequired,
        CancellationToken cancellationToken)
    {
        if (projectId is null)
        {
            throw new NotFoundException(resourceName, resourceId);
        }

        var ownerId = await dbContext.Projects
            .Where(p => p.Id == projectId.Value)
            .Select(p => (Guid?)p.UserId)
            .SingleOrDefaultAsync(cancellationToken);

        if (ownerId is null)
        {
            throw new NotFoundException(resourceName, resourceId);
        }

        if (ownerId.Value == userId)
        {
            return;
        }

        var sharedRoles = await dbContext.ProjectShares
            .Where(ps => ps.ProjectId == projectId.Value)
            .SelectMany(ps => ps.Workspace.Members.Where(m => m.UserId == userId).Select(m => m.Role))
            .ToListAsync(cancellationToken);

        if (sharedRoles.Count == 0)
        {
            throw new ForbiddenException($"You do not have permission to access this {resourceName}.");
        }

        if (writeRequired && !sharedRoles.Any(r => r is "Owner" or "Admin" or "Editor" or "Reviewer"))
        {
            throw new ForbiddenException($"Your team role does not allow modifying this {resourceName}.");
        }
    }

    private static void VerifyStrictOwner(Guid? ownerId, string resourceName, Guid resourceId, Guid userId)
    {
        if (ownerId is null)
        {
            throw new NotFoundException(resourceName, resourceId);
        }

        if (ownerId.Value != userId)
        {
            throw new ForbiddenException($"You do not have permission to access this {resourceName}.");
        }
    }
}
