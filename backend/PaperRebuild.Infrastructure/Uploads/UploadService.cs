using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.Common;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Common;
using PaperRebuild.Domain.Entities;
using PaperRebuild.Domain.Enums;
using PaperRebuild.Domain.Exceptions;
using PaperRebuild.Infrastructure.Options;
using PaperRebuild.Infrastructure.Persistence;

namespace PaperRebuild.Infrastructure.Uploads;

public sealed class UploadService(
    PaperRebuildDbContext dbContext,
    IResourceOwnershipService ownershipService,
    IImageInspectorService imageInspector,
    IObjectStorageService objectStorage,
    ICorrelationIdAccessor correlationIdAccessor,
    IOptions<UploadOptions> uploadOptions,
    TimeProvider timeProvider,
    ILogger<UploadService> logger) : IUploadService
{
    public async Task<BatchUploadResponse> UploadBatchAsync(
        Guid userId,
        Guid projectId,
        IReadOnlyList<UploadInputFile> files,
        UploadType uploadType,
        Guid? pageId,
        string? idempotencyKey,
        bool allowDuplicates,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureProjectOwnerAsync(projectId, userId, cancellationToken);

        if (files.Count == 0)
        {
            throw new DomainValidationException("At least one image file is required.");
        }

        var opts = uploadOptions.Value;
        if (files.Count > opts.MaxBatchFileCount)
        {
            throw new DomainValidationException(
                $"Batch exceeds the maximum of {opts.MaxBatchFileCount} files per request.");
        }

        var project = await dbContext.Projects
            .SingleAsync(p => p.Id == projectId, cancellationToken);

        ValidateUploadTypeAgainstProjectMode(project.InputMode, uploadType);

        if (pageId.HasValue)
        {
            var pageMatchesProject = await dbContext.DocumentPages
                .AnyAsync(p => p.Id == pageId.Value && p.ProjectId == projectId, cancellationToken);

            if (!pageMatchesProject)
            {
                throw new DomainValidationException($"Page '{pageId.Value}' does not belong to project '{projectId}'.");
            }
        }

        var trimmedIdempotencyKey = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim();
        if (trimmedIdempotencyKey is not null && files.Count == 1)
        {
            var existingIdempotent = await dbContext.Uploads
                .AsNoTracking()
                .SingleOrDefaultAsync(u =>
                    u.ProjectId == projectId &&
                    !u.IsDeleted &&
                    u.IdempotencyKey == trimmedIdempotencyKey, cancellationToken);

            if (existingIdempotent is not null)
            {
                var dto = MapToDto(existingIdempotent);
                return new BatchUploadResponse([dto], [], 1, 1, 0);
            }
        }

        var activeCount = await dbContext.Uploads
            .CountAsync(u => u.ProjectId == projectId && !u.IsDeleted && u.ReplacedByUploadId == null, cancellationToken);

        if (activeCount + files.Count > opts.MaxProjectFileCount)
        {
            throw new DomainValidationException(
                $"Project upload limit of {opts.MaxProjectFileCount} active files would be exceeded.");
        }

        var existingHashes = await dbContext.Uploads
            .AsNoTracking()
            .Where(u => u.ProjectId == projectId && !u.IsDeleted && u.ReplacedByUploadId == null)
            .Select(u => new { u.Id, u.Sha256Hash })
            .ToListAsync(cancellationToken);

        var hashLookup = existingHashes
            .GroupBy(x => x.Sha256Hash, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);

        var limits = new UploadLimitsConfig(
            opts.MaxFileSizeBytes,
            opts.MaxBatchFileCount,
            opts.MaxProjectFileCount,
            opts.MaxImageWidth,
            opts.MaxImageHeight,
            opts.MaxTotalPixels);

        var uploaded = new List<UploadDto>();
        var rejected = new List<UploadFailureItemDto>();

        for (var i = 0; i < files.Count; i++)
        {
            var file = files[i];
            var safeFileName = SanitizeFileName(file.FileName);

            try
            {
                if (file.Length <= 0)
                {
                    throw new DomainValidationException("Empty files are not allowed.");
                }

                if (file.Length > opts.MaxFileSizeBytes)
                {
                    throw new DomainValidationException(
                        $"File size ({file.Length} bytes) exceeds limit ({opts.MaxFileSizeBytes} bytes).");
                }

                await using var buffer = new MemoryStream();
                await using (var sourceStream = file.OpenStream())
                {
                    await sourceStream.CopyToAsync(buffer, cancellationToken);
                }

                if (buffer.Length == 0 || buffer.Length > opts.MaxFileSizeBytes)
                {
                    throw new DomainValidationException("File size is outside allowed bounds.");
                }

                buffer.Position = 0;
                var hashBytes = await SHA256.HashDataAsync(buffer, cancellationToken);
                var sha256 = Convert.ToHexStringLower(hashBytes);

                buffer.Position = 0;
                var inspected = await imageInspector.InspectAndPrepareWorkingCopyAsync(
                    buffer, safeFileName, limits, cancellationToken);

                if (!allowDuplicates && hashLookup.TryGetValue(sha256, out var duplicateId))
                {
                    if (files.Count == 1)
                    {
                        throw new ConflictException($"Duplicate upload detected (matches upload '{duplicateId}').");
                    }

                    rejected.Add(new UploadFailureItemDto(
                        safeFileName,
                        ErrorCodes.Conflict,
                        $"Duplicate checksum matches existing upload '{duplicateId}'.",
                        duplicateId));
                    continue;
                }

                var uploadId = Guid.NewGuid();
                var originalKey = $"projects/{projectId}/uploads/{uploadId}/original.{inspected.NormalizedExtension}";
                buffer.Position = 0;
                await objectStorage.PutObjectAsync(originalKey, buffer, inspected.DetectedContentType, cancellationToken);

                string? workingKey = null;
                if (inspected.WorkingCopyBytes is not null && inspected.WorkingContentType is not null)
                {
                    workingKey = $"projects/{projectId}/uploads/{uploadId}/working.png";
                    await using var workingStream = new MemoryStream(inspected.WorkingCopyBytes);
                    await objectStorage.PutObjectAsync(workingKey, workingStream, inspected.WorkingContentType, cancellationToken);
                }

                var now = timeProvider.GetUtcNow();
                var itemIdempotencyKey = trimmedIdempotencyKey is null
                    ? null
                    : (files.Count == 1 ? trimmedIdempotencyKey : $"{trimmedIdempotencyKey}:{i}");

                var entity = new Upload
                {
                    Id = uploadId,
                    ProjectId = projectId,
                    PageId = pageId,
                    StorageKey = originalKey,
                    WorkingStorageKey = workingKey,
                    OriginalFilename = safeFileName,
                    ContentType = inspected.DetectedContentType,
                    FileSize = buffer.Length,
                    Sha256Hash = sha256,
                    UploadType = uploadType,
                    Width = inspected.Width,
                    Height = inspected.Height,
                    ExifOrientation = inspected.ExifOrientation,
                    VersionNumber = 1,
                    IsDeleted = false,
                    IdempotencyKey = itemIdempotencyKey,
                    CreatedAt = now
                };

                dbContext.Uploads.Add(entity);
                dbContext.AuditEvents.Add(new AuditEvent
                {
                    Id = Guid.NewGuid(),
                    UserId = userId,
                    ProjectId = projectId,
                    Action = "upload.created",
                    EntityType = "upload",
                    EntityId = entity.Id,
                    MetadataJson = JsonSerializer.Serialize(new
                    {
                        entity.OriginalFilename,
                        entity.FileSize,
                        entity.Sha256Hash,
                        entity.UploadType,
                        entity.PageId
                    }),
                    CorrelationId = correlationIdAccessor.CorrelationId,
                    CreatedAt = now
                });

                if (project.Status == ProjectStatus.Draft)
                {
                    project.Status = ProjectStatus.Uploading;
                    project.UpdatedAt = now;
                }

                await dbContext.SaveChangesAsync(cancellationToken);

                hashLookup.TryAdd(sha256, entity.Id);
                uploaded.Add(MapToDto(entity));
            }
            catch (ConflictException) when (files.Count == 1)
            {
                throw;
            }
            catch (DomainValidationException) when (files.Count == 1)
            {
                throw;
            }
            catch (DomainValidationException ex)
            {
                rejected.Add(new UploadFailureItemDto(safeFileName, ex.ErrorCode, ex.Message));
            }
        }

        logger.LogInformation(
            "Batch upload completed for project {ProjectId}: {Succeeded} succeeded, {Rejected} rejected",
            projectId, uploaded.Count, rejected.Count);

        return new BatchUploadResponse(
            uploaded,
            rejected,
            files.Count,
            uploaded.Count,
            rejected.Count);
    }

    public async Task<PagedResult<UploadDto>> ListByProjectAsync(
        Guid userId,
        Guid projectId,
        UploadListQuery query,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureProjectOwnerAsync(projectId, userId, cancellationToken);

        var baseQuery = dbContext.Uploads
            .AsNoTracking()
            .Include(u => u.PreprocessingResult)
            .Where(u => u.ProjectId == projectId && !u.IsDeleted);

        if (!query.IncludeReplaced)
        {
            baseQuery = baseQuery.Where(u => u.ReplacedByUploadId == null);
        }

        if (query.PageId.HasValue)
        {
            baseQuery = baseQuery.Where(u => u.PageId == query.PageId.Value);
        }

        if (query.UploadType.HasValue)
        {
            baseQuery = baseQuery.Where(u => u.UploadType == query.UploadType.Value);
        }

        baseQuery = query.SortDirection == SortDirection.Asc
            ? baseQuery.OrderBy(u => u.CreatedAt)
            : baseQuery.OrderByDescending(u => u.CreatedAt);

        var paged = await baseQuery
            .Select(u => MapToDto(u))
            .ToPagedResultAsync(new PagedRequest(query.Page, query.PageSize), cancellationToken);

        return paged;
    }

    public async Task<UploadDto> GetByIdAsync(Guid userId, Guid uploadId, CancellationToken cancellationToken)
    {
        await ownershipService.EnsureUploadOwnerAsync(uploadId, userId, cancellationToken);

        var upload = await dbContext.Uploads
            .AsNoTracking()
            .Include(u => u.PreprocessingResult)
            .SingleOrDefaultAsync(u => u.Id == uploadId && !u.IsDeleted, cancellationToken)
            ?? throw new NotFoundException("Upload", uploadId);

        return MapToDto(upload);
    }

    public async Task<UploadDto> UpdateAsync(
        Guid userId,
        Guid uploadId,
        UpdateUploadRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureUploadOwnerAsync(uploadId, userId, cancellationToken);

        var upload = await dbContext.Uploads
            .Include(u => u.Project)
            .SingleOrDefaultAsync(u => u.Id == uploadId && !u.IsDeleted, cancellationToken)
            ?? throw new NotFoundException("Upload", uploadId);

        if (request.UpdatePageId)
        {
            if (request.PageId.HasValue)
            {
                var validPage = await dbContext.DocumentPages
                    .AnyAsync(p => p.Id == request.PageId.Value && p.ProjectId == upload.ProjectId, cancellationToken);
                if (!validPage)
                {
                    throw new DomainValidationException(
                        $"Page '{request.PageId.Value}' does not belong to project '{upload.ProjectId}'.");
                }
            }

            upload.PageId = request.PageId;
        }

        if (request.UploadType.HasValue)
        {
            ValidateUploadTypeAgainstProjectMode(upload.Project.InputMode, request.UploadType.Value);
            upload.UploadType = request.UploadType.Value;
        }

        var now = timeProvider.GetUtcNow();
        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = upload.ProjectId,
            Action = "upload.updated",
            EntityType = "upload",
            EntityId = upload.Id,
            MetadataJson = JsonSerializer.Serialize(new { upload.PageId, upload.UploadType }),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        return MapToDto(upload);
    }

    public async Task<UploadDto> ReplaceAsync(
        Guid userId,
        Guid uploadId,
        UploadInputFile file,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureUploadOwnerAsync(uploadId, userId, cancellationToken);

        var existing = await dbContext.Uploads
            .SingleOrDefaultAsync(u => u.Id == uploadId && !u.IsDeleted, cancellationToken)
            ?? throw new NotFoundException("Upload", uploadId);

        if (existing.ReplacedByUploadId.HasValue)
        {
            throw new ConflictException("This upload has already been superseded by a newer version.");
        }

        var opts = uploadOptions.Value;
        if (file.Length <= 0 || file.Length > opts.MaxFileSizeBytes)
        {
            throw new DomainValidationException("Replacement file size is outside allowed bounds.");
        }

        var safeFileName = SanitizeFileName(file.FileName);
        await using var buffer = new MemoryStream();
        await using (var source = file.OpenStream())
        {
            await source.CopyToAsync(buffer, cancellationToken);
        }

        buffer.Position = 0;
        var sha256 = Convert.ToHexStringLower(await SHA256.HashDataAsync(buffer, cancellationToken));

        var limits = new UploadLimitsConfig(
            opts.MaxFileSizeBytes,
            opts.MaxBatchFileCount,
            opts.MaxProjectFileCount,
            opts.MaxImageWidth,
            opts.MaxImageHeight,
            opts.MaxTotalPixels);

        buffer.Position = 0;
        var inspected = await imageInspector.InspectAndPrepareWorkingCopyAsync(
            buffer, safeFileName, limits, cancellationToken);

        var newUploadId = Guid.NewGuid();
        var originalKey = $"projects/{existing.ProjectId}/uploads/{newUploadId}/original.{inspected.NormalizedExtension}";
        buffer.Position = 0;
        await objectStorage.PutObjectAsync(originalKey, buffer, inspected.DetectedContentType, cancellationToken);

        string? workingKey = null;
        if (inspected.WorkingCopyBytes is not null && inspected.WorkingContentType is not null)
        {
            workingKey = $"projects/{existing.ProjectId}/uploads/{newUploadId}/working.png";
            await using var workingStream = new MemoryStream(inspected.WorkingCopyBytes);
            await objectStorage.PutObjectAsync(workingKey, workingStream, inspected.WorkingContentType, cancellationToken);
        }

        var now = timeProvider.GetUtcNow();
        var replacement = new Upload
        {
            Id = newUploadId,
            ProjectId = existing.ProjectId,
            PageId = existing.PageId,
            StorageKey = originalKey,
            WorkingStorageKey = workingKey,
            OriginalFilename = safeFileName,
            ContentType = inspected.DetectedContentType,
            FileSize = buffer.Length,
            Sha256Hash = sha256,
            UploadType = existing.UploadType,
            Width = inspected.Width,
            Height = inspected.Height,
            ExifOrientation = inspected.ExifOrientation,
            VersionNumber = existing.VersionNumber + 1,
            IsDeleted = false,
            CreatedAt = now
        };

        existing.ReplacedByUploadId = replacement.Id;
        dbContext.Uploads.Add(replacement);
        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = existing.ProjectId,
            Action = "upload.replaced",
            EntityType = "upload",
            EntityId = replacement.Id,
            MetadataJson = JsonSerializer.Serialize(new
            {
                previousUploadId = existing.Id,
                newUploadId = replacement.Id,
                replacement.VersionNumber
            }),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        return MapToDto(replacement);
    }

    public async Task DeleteAsync(Guid userId, Guid uploadId, CancellationToken cancellationToken)
    {
        await ownershipService.EnsureUploadOwnerAsync(uploadId, userId, cancellationToken);

        var upload = await dbContext.Uploads
            .SingleOrDefaultAsync(u => u.Id == uploadId && !u.IsDeleted, cancellationToken)
            ?? throw new NotFoundException("Upload", uploadId);

        var now = timeProvider.GetUtcNow();
        upload.IsDeleted = true;
        upload.DeletedAt = now;

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = upload.ProjectId,
            Action = "upload.deleted",
            EntityType = "upload",
            EntityId = upload.Id,
            MetadataJson = JsonSerializer.Serialize(new { upload.OriginalFilename, upload.VersionNumber }),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task<SignedUrlResponse> GetSignedReadUrlAsync(
        Guid userId,
        Guid uploadId,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureUploadOwnerAsync(uploadId, userId, cancellationToken);

        var upload = await dbContext.Uploads
            .AsNoTracking()
            .Include(u => u.PreprocessingResult)
            .SingleOrDefaultAsync(u => u.Id == uploadId && !u.IsDeleted, cancellationToken)
            ?? throw new NotFoundException("Upload", uploadId);

        var ttl = TimeSpan.FromSeconds(Math.Clamp(uploadOptions.Value.SignedUrlExpirySeconds, 30, 3600));
        var url = await objectStorage.GetPresignedReadUrlAsync(upload.StorageKey, ttl, cancellationToken);
        return new SignedUrlResponse(upload.Id, url, timeProvider.GetUtcNow().Add(ttl));
    }

    public async Task<(Stream Content, string ContentType, string FileName)> OpenContentStreamAsync(
        Guid userId,
        Guid uploadId,
        bool workingCopy,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureUploadOwnerAsync(uploadId, userId, cancellationToken);

        var upload = await dbContext.Uploads
            .AsNoTracking()
            .Include(u => u.PreprocessingResult)
            .SingleOrDefaultAsync(u => u.Id == uploadId && !u.IsDeleted, cancellationToken)
            ?? throw new NotFoundException("Upload", uploadId);

        var preferredWorkingKey = upload.PreprocessingResult?.WorkingStorageKey ?? upload.WorkingStorageKey;
        var useWorking = workingCopy && !string.IsNullOrWhiteSpace(preferredWorkingKey);
        var key = useWorking ? preferredWorkingKey! : upload.StorageKey;
        var contentType = useWorking ? "image/png" : upload.ContentType;

        var stream = await objectStorage.GetObjectAsync(key, cancellationToken);
        return (stream, contentType, upload.OriginalFilename);
    }

    public async Task<MultipartCleanupResponse> CleanupAbandonedUploadsAsync(CancellationToken cancellationToken)
    {
        var maxAge = TimeSpan.FromHours(Math.Max(1, uploadOptions.Value.AbandonedMultipartAgeHours));
        var count = await objectStorage.CleanupAbandonedMultipartUploadsAsync(maxAge, cancellationToken);
        return new MultipartCleanupResponse(count, timeProvider.GetUtcNow());
    }

    private static void ValidateUploadTypeAgainstProjectMode(InputMode projectMode, UploadType uploadType)
    {
        if (projectMode == InputMode.Individual && uploadType != UploadType.Individual)
        {
            throw new DomainValidationException("This project only accepts individual fragment uploads.");
        }

        if (projectMode == InputMode.Combined && uploadType != UploadType.Combined)
        {
            throw new DomainValidationException("This project only accepts combined photograph uploads.");
        }
    }

    private static string SanitizeFileName(string? fileName)
    {
        var baseName = Path.GetFileName(fileName ?? string.Empty).Trim();
        return string.IsNullOrWhiteSpace(baseName) ? "upload.bin" : baseName;
    }

    private static UploadDto MapToDto(Upload u) => new(
        u.Id,
        u.ProjectId,
        u.PageId,
        u.OriginalFilename,
        u.ContentType,
        u.FileSize,
        u.Sha256Hash,
        u.UploadType,
        u.Width,
        u.Height,
        u.ExifOrientation,
        u.VersionNumber,
        u.ReplacedByUploadId,
        !string.IsNullOrWhiteSpace(u.PreprocessingResult?.WorkingStorageKey ?? u.WorkingStorageKey),
        u.CreatedAt,
        u.PreprocessingResult?.QualityStatus,
        u.PreprocessingResult?.QualityScore,
        u.PreprocessingResult is not null,
        u.PreprocessingResult?.WarningCount ?? 0);
}
