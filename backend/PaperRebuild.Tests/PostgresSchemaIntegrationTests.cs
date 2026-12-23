using Microsoft.EntityFrameworkCore;
using PaperRebuild.Application.Common;
using PaperRebuild.Domain.Entities;
using PaperRebuild.Domain.Enums;
using PaperRebuild.Infrastructure.Persistence;

namespace PaperRebuild.Tests;

public sealed class PostgresSchemaIntegrationTests : IAsyncLifetime
{
    private readonly PostgresTestDatabase _testDb = new();

    public Task InitializeAsync() => _testDb.InitializeAsync();
    public Task DisposeAsync() => _testDb.DisposeAsync();

    [Fact]
    public async Task Migrations_ApplyCleanlyToEmptyDatabase_AndEnforceConstraints()
    {
        await using var db = _testDb.CreateDbContext();

        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = "owner@example.test",
            PasswordHash = "hashed-secret",
            DisplayName = "Owner"
        };
        var project = new Project
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Name = "Torn Contract",
            InputMode = InputMode.Mixed,
            OutputMode = OutputMode.Both,
            PageMode = PageMode.Single,
            CutType = CutType.Irregular
        };
        var page = new DocumentPage
        {
            Id = Guid.NewGuid(),
            ProjectId = project.Id,
            PageNumber = 1,
            PageSize = "A4",
            Width = 2480,
            Height = 3508
        };
        var upload = new Upload
        {
            Id = Guid.NewGuid(),
            ProjectId = project.Id,
            PageId = page.Id,
            StorageKey = "projects/p1/uploads/u1.png",
            OriginalFilename = "frag.png",
            ContentType = "image/png",
            FileSize = 1024,
            Sha256Hash = new string('a', 64),
            UploadType = UploadType.Combined
        };
        var fragA = new Fragment
        {
            Id = Guid.NewGuid(),
            PageId = page.Id,
            UploadId = upload.Id,
            FragmentCode = "P01-F0001",
            ImageStorageKey = "projects/p1/fragments/f1.png",
            EdgeType = EdgeType.Irregular
        };
        var fragB = new Fragment
        {
            Id = Guid.NewGuid(),
            PageId = page.Id,
            UploadId = upload.Id,
            FragmentCode = "P01-F0002",
            ImageStorageKey = "projects/p1/fragments/f2.png",
            EdgeType = EdgeType.Straight
        };
        var job = new ReconstructionJob
        {
            Id = Guid.NewGuid(),
            PageId = page.Id,
            ProgressPercent = 50,
            Status = JobStatus.Processing
        };
        var version = new ReconstructionVersion
        {
            Id = Guid.NewGuid(),
            JobId = job.Id,
            VersionNumber = 1,
            CreatedByUserId = user.Id
        };

        db.Users.Add(user);
        db.Projects.Add(project);
        db.DocumentPages.Add(page);
        db.Uploads.Add(upload);
        db.Fragments.AddRange(fragA, fragB);
        db.ReconstructionJobs.Add(job);
        db.ReconstructionVersions.Add(version);
        await db.SaveChangesAsync();

        db.Users.Add(new User { Id = Guid.NewGuid(), Email = "owner@example.test", PasswordHash = "x" });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();

        db.CandidateMatches.Add(new CandidateMatch
        {
            Id = Guid.NewGuid(),
            JobId = job.Id,
            FragmentAId = fragA.Id,
            FragmentBId = fragA.Id,
            Score = 0.9
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();

        db.Projects.Add(new Project
        {
            Id = Guid.NewGuid(),
            UserId = Guid.NewGuid(),
            Name = "Orphan Project"
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();

        var paged = await db.Fragments
            .Where(f => f.PageId == page.Id)
            .OrderBy(f => f.FragmentCode)
            .ToPagedResultAsync(new PagedRequest(Page: 1, PageSize: 1));

        Assert.Equal(2, paged.TotalCount);
        Assert.Equal(2, paged.TotalPages);
        Assert.True(paged.HasNextPage);
        Assert.False(paged.HasPreviousPage);
        Assert.Single(paged.Items);
        Assert.Equal("P01-F0001", paged.Items[0].FragmentCode);
    }
}
