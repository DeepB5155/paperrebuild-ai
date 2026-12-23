using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.Common;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Entities;
using PaperRebuild.Domain.Enums;
using PaperRebuild.Domain.Exceptions;
using PaperRebuild.Infrastructure.Persistence;

namespace PaperRebuild.Infrastructure.Fragments;

public sealed class FragmentService(
    PaperRebuildDbContext dbContext,
    IResourceOwnershipService ownershipService,
    IAiSegmentationClient aiClient,
    IObjectStorageService objectStorage,
    ICorrelationIdAccessor correlationIdAccessor,
    TimeProvider timeProvider,
    ILogger<FragmentService> logger) : IFragmentService
{
    private const string CurrentAlgorithmVersion = "1.0.0";

    private static readonly JsonSerializerOptions CamelJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private sealed record StoredBoundaryPayload(
        IReadOnlyList<IReadOnlyList<double>> SourcePolygon,
        IReadOnlyList<IReadOnlyList<double>> LocalPolygon,
        double AreaPx,
        double PerimeterPx);

    public async Task<DetectFragmentsResponse> DetectForPageAsync(
        Guid userId,
        Guid pageId,
        DetectFragmentsRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsurePageOwnerAsync(pageId, userId, cancellationToken);

        var page = await dbContext.DocumentPages
            .AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == pageId, cancellationToken)
            ?? throw new NotFoundException("DocumentPage", pageId);

        var uploadsQuery = dbContext.Uploads
            .Include(u => u.PreprocessingResult)
            .Where(u => u.ProjectId == page.ProjectId && u.PageId == pageId && !u.IsDeleted && u.ReplacedByUploadId == null);

        if (request.UploadId.HasValue)
        {
            uploadsQuery = uploadsQuery.Where(u => u.Id == request.UploadId.Value);
        }

        var uploads = await uploadsQuery.OrderBy(u => u.CreatedAt).ToListAsync(cancellationToken);
        if (uploads.Count == 0)
        {
            throw new DomainValidationException(
                "No active uploads are assigned to this page yet. Assign uploaded images to this page before detection.");
        }

        return await RunDetectionForUploadsAsync(userId, page, uploads, request, cancellationToken);
    }

    public async Task<DetectFragmentsResponse> DetectForUploadAsync(
        Guid userId,
        Guid uploadId,
        Guid? targetPageId,
        DetectFragmentsRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureUploadOwnerAsync(uploadId, userId, cancellationToken);

        var upload = await dbContext.Uploads
            .Include(u => u.PreprocessingResult)
            .Include(u => u.Project)
            .SingleOrDefaultAsync(u => u.Id == uploadId && !u.IsDeleted, cancellationToken)
            ?? throw new NotFoundException("Upload", uploadId);

        var effectivePageId = targetPageId ?? upload.PageId;
        if (!effectivePageId.HasValue)
        {
            var pages = await dbContext.DocumentPages
                .AsNoTracking()
                .Where(p => p.ProjectId == upload.ProjectId)
                .OrderBy(p => p.PageNumber)
                .ToListAsync(cancellationToken);

            if (pages.Count == 1)
            {
                effectivePageId = pages[0].Id;
                upload.PageId = effectivePageId;
            }
            else
            {
                throw new DomainValidationException(
                    "Assign this upload to a page before running fragment segmentation.");
            }
        }

        var page = await dbContext.DocumentPages
            .AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == effectivePageId.Value && p.ProjectId == upload.ProjectId, cancellationToken)
            ?? throw new DomainValidationException("Target page does not belong to this upload's project.");

        if (upload.PageId != page.Id)
        {
            upload.PageId = page.Id;
        }

        return await RunDetectionForUploadsAsync(userId, page, [upload], request, cancellationToken);
    }

    public async Task<PagedResult<FragmentDetailDto>> ListByPageAsync(
        Guid userId,
        Guid pageId,
        FragmentListQuery query,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsurePageOwnerAsync(pageId, userId, cancellationToken);

        var baseQuery = dbContext.Fragments
            .AsNoTracking()
            .Include(f => f.Features)
            .Where(f => f.PageId == pageId && !f.IsDeleted);

        if (query.UploadId.HasValue)
        {
            baseQuery = baseQuery.Where(f => f.UploadId == query.UploadId.Value);
        }

        if (query.EdgeType.HasValue)
        {
            baseQuery = baseQuery.Where(f => f.EdgeType == query.EdgeType.Value);
        }

        if (query.DetectionStatus.HasValue)
        {
            baseQuery = baseQuery.Where(f => f.DetectionStatus == query.DetectionStatus.Value);
        }

        if (query.MinQualityScore.HasValue)
        {
            baseQuery = baseQuery.Where(f => (f.QualityScore ?? 0) >= query.MinQualityScore.Value);
        }

        baseQuery = query.SortDirection == SortDirection.Desc
            ? baseQuery.OrderByDescending(f => f.FragmentCode)
            : baseQuery.OrderBy(f => f.FragmentCode);

        var paged = await baseQuery.ToPagedResultAsync(new PagedRequest(query.Page, query.PageSize), cancellationToken);
        return new PagedResult<FragmentDetailDto>(
            paged.Items.Select(MapToDto).ToList(),
            paged.Page,
            paged.PageSize,
            paged.TotalCount);
    }

    public async Task<FragmentDetailDto> GetByIdAsync(Guid userId, Guid fragmentId, CancellationToken cancellationToken)
    {
        await ownershipService.EnsureFragmentOwnerAsync(fragmentId, userId, cancellationToken);

        var fragment = await dbContext.Fragments
            .AsNoTracking()
            .Include(f => f.Features)
            .SingleOrDefaultAsync(f => f.Id == fragmentId && !f.IsDeleted, cancellationToken)
            ?? throw new NotFoundException("Fragment", fragmentId);

        return MapToDto(fragment);
    }

    public async Task<FragmentDetailDto> UpdateAsync(
        Guid userId,
        Guid fragmentId,
        UpdateFragmentRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureFragmentOwnerAsync(fragmentId, userId, cancellationToken);

        var fragment = await dbContext.Fragments
            .Include(f => f.Upload)
            .ThenInclude(u => u.PreprocessingResult)
            .SingleOrDefaultAsync(f => f.Id == fragmentId && !f.IsDeleted, cancellationToken)
            ?? throw new NotFoundException("Fragment", fragmentId);

        var now = timeProvider.GetUtcNow();

        if (request.Polygon is { Count: >= 3 })
        {
            var workingKey = ResolveWorkingKey(fragment.Upload);
            var artifact = await aiClient.ExtractPolygonAsync(
                new AiExtractPolygonCommand(
                    fragment.UploadId,
                    fragment.Upload.ProjectId,
                    fragment.PageId,
                    workingKey,
                    request.Polygon),
                cancellationToken);

            ApplyArtifactToFragment(fragment, artifact, CurrentAlgorithmVersion, now);
            fragment.DetectionStatus = request.DetectionStatus ?? FragmentDetectionStatus.Corrected;
            fragment.LineageJson = JsonSerializer.Serialize(
                new FragmentLineageDto("manual_boundary_edit", [fragment.Id], "User updated polygon vertices."),
                CamelJson);
        }

        if (request.EdgeType.HasValue)
        {
            fragment.EdgeType = request.EdgeType.Value;
        }

        if (request.RotationHint.HasValue)
        {
            fragment.RotationHint = request.RotationHint.Value;
        }

        if (request.DetectionStatus.HasValue)
        {
            fragment.DetectionStatus = request.DetectionStatus.Value;
        }

        fragment.UpdatedAt = now;

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = fragment.Upload.ProjectId,
            Action = "fragment.updated",
            EntityType = "fragment",
            EntityId = fragment.Id,
            MetadataJson = JsonSerializer.Serialize(new
            {
                fragment.FragmentCode,
                fragment.DetectionStatus,
                fragment.EdgeType,
                HasPolygonEdit = request.Polygon is { Count: >= 3 }
            }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        return MapToDto(fragment);
    }

    public async Task<IReadOnlyList<FragmentDetailDto>> SplitAsync(
        Guid userId,
        Guid fragmentId,
        SplitFragmentRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureFragmentOwnerAsync(fragmentId, userId, cancellationToken);

        var parent = await dbContext.Fragments
            .Include(f => f.Page)
            .Include(f => f.Upload)
            .ThenInclude(u => u.PreprocessingResult)
            .SingleOrDefaultAsync(f => f.Id == fragmentId && !f.IsDeleted, cancellationToken)
            ?? throw new NotFoundException("Fragment", fragmentId);

        if (request.CutStart.Count != 2 || request.CutEnd.Count != 2)
        {
            throw new DomainValidationException("Split requires two 2D points [x, y] defining the cut line.");
        }

        var boundary = DeserializeBoundary(parent.BoundaryJson);
        if (boundary.SourcePolygon.Count < 3)
        {
            throw new DomainValidationException("Parent fragment does not have a valid polygon to split.");
        }

        var workingKey = ResolveWorkingKey(parent.Upload);
        var parts = await aiClient.SplitAsync(
            new AiSplitFragmentCommand(
                parent.UploadId,
                parent.Upload.ProjectId,
                parent.PageId,
                workingKey,
                boundary.SourcePolygon,
                request.CutStart,
                request.CutEnd,
                request.MinimumFragmentArea),
            cancellationToken);

        var now = timeProvider.GetUtcNow();
        var nextSeq = await GetNextCodeSequenceAsync(parent.PageId, cancellationToken);

        parent.IsDeleted = true;
        parent.DeletedAt = now;
        parent.DetectionStatus = FragmentDetectionStatus.Rejected;
        parent.UpdatedAt = now;

        var createdChildren = new List<Fragment>(parts.Count);
        foreach (var artifact in parts)
        {
            var code = FormatFragmentCode(parent.Page.PageNumber, nextSeq++);
            var child = new Fragment
            {
                Id = Guid.NewGuid(),
                PageId = parent.PageId,
                UploadId = parent.UploadId,
                FragmentCode = code,
                DetectionStatus = FragmentDetectionStatus.Corrected,
                LineageJson = JsonSerializer.Serialize(
                    new FragmentLineageDto("manual_split", [parent.Id], $"Split from {parent.FragmentCode}"),
                    CamelJson),
                CreatedAt = now,
                UpdatedAt = now
            };
            ApplyArtifactToFragment(child, artifact, CurrentAlgorithmVersion, now);
            dbContext.Fragments.Add(child);
            createdChildren.Add(child);
        }

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = parent.Upload.ProjectId,
            Action = "fragment.split",
            EntityType = "fragment",
            EntityId = parent.Id,
            MetadataJson = JsonSerializer.Serialize(new
            {
                ParentCode = parent.FragmentCode,
                ChildCodes = createdChildren.Select(c => c.FragmentCode).ToArray()
            }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        return createdChildren.Select(MapToDto).ToList();
    }

    public async Task<FragmentDetailDto> MergeAsync(
        Guid userId,
        Guid pageId,
        MergeFragmentsRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsurePageOwnerAsync(pageId, userId, cancellationToken);

        var distinctIds = request.FragmentIds.Distinct().ToList();
        if (distinctIds.Count < 2)
        {
            throw new DomainValidationException("Select at least 2 distinct fragments to merge.");
        }

        var sources = await dbContext.Fragments
            .Include(f => f.Page)
            .Include(f => f.Upload)
            .ThenInclude(u => u.PreprocessingResult)
            .Where(f => f.PageId == pageId && !f.IsDeleted && distinctIds.Contains(f.Id))
            .ToListAsync(cancellationToken);

        if (sources.Count != distinctIds.Count)
        {
            throw new DomainValidationException("All fragments to merge must belong to the target page and be active.");
        }

        var uploadId = sources[0].UploadId;
        if (sources.Any(s => s.UploadId != uploadId))
        {
            throw new DomainValidationException("Only fragments detected on the same source upload can be merged.");
        }

        var polygons = sources
            .Select(s => DeserializeBoundary(s.BoundaryJson).SourcePolygon)
            .Where(p => p.Count >= 3)
            .ToList();

        if (polygons.Count != sources.Count)
        {
            throw new DomainValidationException("One or more selected fragments lack valid boundary polygons.");
        }

        var upload = sources[0].Upload;
        var workingKey = ResolveWorkingKey(upload);
        var mergedArtifact = await aiClient.MergeAsync(
            new AiMergeFragmentsCommand(uploadId, upload.ProjectId, pageId, workingKey, polygons),
            cancellationToken);

        var now = timeProvider.GetUtcNow();
        var nextSeq = await GetNextCodeSequenceAsync(pageId, cancellationToken);
        var code = FormatFragmentCode(sources[0].Page.PageNumber, nextSeq);

        foreach (var src in sources)
        {
            src.IsDeleted = true;
            src.DeletedAt = now;
            src.DetectionStatus = FragmentDetectionStatus.Rejected;
            src.UpdatedAt = now;
        }

        var merged = new Fragment
        {
            Id = Guid.NewGuid(),
            PageId = pageId,
            UploadId = uploadId,
            FragmentCode = code,
            DetectionStatus = FragmentDetectionStatus.Corrected,
            LineageJson = JsonSerializer.Serialize(
                new FragmentLineageDto(
                    "manual_merge",
                    sources.Select(s => s.Id).ToList(),
                    $"Merged from {string.Join(", ", sources.Select(s => s.FragmentCode))}"),
                CamelJson),
            CreatedAt = now,
            UpdatedAt = now
        };
        ApplyArtifactToFragment(merged, mergedArtifact, CurrentAlgorithmVersion, now);
        dbContext.Fragments.Add(merged);

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = upload.ProjectId,
            Action = "fragment.merged",
            EntityType = "fragment",
            EntityId = merged.Id,
            MetadataJson = JsonSerializer.Serialize(new
            {
                MergedCode = code,
                SourceCodes = sources.Select(s => s.FragmentCode).ToArray()
            }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        return MapToDto(merged);
    }

    public async Task<ConfirmFragmentsResponse> ConfirmPageFragmentsAsync(
        Guid userId,
        Guid pageId,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsurePageOwnerAsync(pageId, userId, cancellationToken);

        var page = await dbContext.DocumentPages
            .SingleOrDefaultAsync(p => p.Id == pageId, cancellationToken)
            ?? throw new NotFoundException("DocumentPage", pageId);

        var activeFragments = await dbContext.Fragments
            .Where(f => f.PageId == pageId && !f.IsDeleted)
            .ToListAsync(cancellationToken);

        if (activeFragments.Count == 0)
        {
            throw new DomainValidationException("Detect or add at least one fragment before confirming the page set.");
        }

        var now = timeProvider.GetUtcNow();
        foreach (var frag in activeFragments)
        {
            if (frag.DetectionStatus == FragmentDetectionStatus.Detected)
            {
                frag.DetectionStatus = FragmentDetectionStatus.Reviewed;
                frag.UpdatedAt = now;
            }
        }

        if (page.Status == PageStatus.Draft)
        {
            page.Status = PageStatus.Ready;
            page.UpdatedAt = now;
        }

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = page.ProjectId,
            Action = "page.fragments_confirmed",
            EntityType = "document_page",
            EntityId = page.Id,
            MetadataJson = JsonSerializer.Serialize(new { ConfirmedCount = activeFragments.Count }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        return new ConfirmFragmentsResponse(page.Id, activeFragments.Count, page.Status);
    }

    public async Task DeleteAsync(Guid userId, Guid fragmentId, CancellationToken cancellationToken)
    {
        await ownershipService.EnsureFragmentOwnerAsync(fragmentId, userId, cancellationToken);

        var fragment = await dbContext.Fragments
            .Include(f => f.Page)
            .SingleOrDefaultAsync(f => f.Id == fragmentId && !f.IsDeleted, cancellationToken)
            ?? throw new NotFoundException("Fragment", fragmentId);

        var now = timeProvider.GetUtcNow();
        fragment.IsDeleted = true;
        fragment.DeletedAt = now;
        fragment.DetectionStatus = FragmentDetectionStatus.Rejected;
        fragment.UpdatedAt = now;

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = fragment.Page.ProjectId,
            Action = "fragment.deleted",
            EntityType = "fragment",
            EntityId = fragment.Id,
            MetadataJson = JsonSerializer.Serialize(new { fragment.FragmentCode }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task<(Stream Content, string ContentType, string FileName)> OpenAssetStreamAsync(
        Guid userId,
        Guid fragmentId,
        string assetKind,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureFragmentOwnerAsync(fragmentId, userId, cancellationToken);

        var fragment = await dbContext.Fragments
            .AsNoTracking()
            .Include(f => f.Features)
            .SingleOrDefaultAsync(f => f.Id == fragmentId && !f.IsDeleted, cancellationToken)
            ?? throw new NotFoundException("Fragment", fragmentId);

        var isMask = string.Equals(assetKind, "mask", StringComparison.OrdinalIgnoreCase);
        var key = isMask
            ? (fragment.MaskStorageKey ?? throw new NotFoundException("FragmentMask", fragmentId))
            : fragment.ImageStorageKey;

        var stream = await objectStorage.GetObjectAsync(key, cancellationToken);
        var name = isMask ? $"{fragment.FragmentCode}_mask.png" : $"{fragment.FragmentCode}.png";
        return (stream, "image/png", name);
    }

    public async Task<(Stream Content, string ContentType, string FileName)> OpenUploadOverlayStreamAsync(
        Guid userId,
        Guid uploadId,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureUploadOwnerAsync(uploadId, userId, cancellationToken);

        var upload = await dbContext.Uploads
            .AsNoTracking()
            .SingleOrDefaultAsync(u => u.Id == uploadId && !u.IsDeleted, cancellationToken)
            ?? throw new NotFoundException("Upload", uploadId);

        if (string.IsNullOrWhiteSpace(upload.SegmentationOverlayStorageKey))
        {
            throw new NotFoundException("SegmentationOverlay", uploadId);
        }

        var stream = await objectStorage.GetObjectAsync(upload.SegmentationOverlayStorageKey, cancellationToken);
        return (stream, "image/png", $"{Path.GetFileNameWithoutExtension(upload.OriginalFilename)}_overlay.png");
    }

    private async Task<DetectFragmentsResponse> RunDetectionForUploadsAsync(
        Guid userId,
        DocumentPage page,
        List<Upload> uploads,
        DetectFragmentsRequest request,
        CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var nextSeq = await GetNextCodeSequenceAsync(page.Id, cancellationToken);
        var createdFragments = new List<Fragment>();

        foreach (var upload in uploads)
        {
            if (request.ReplaceExisting)
            {
                var prior = await dbContext.Fragments
                    .Where(f => f.PageId == page.Id && f.UploadId == upload.Id && !f.IsDeleted)
                    .ToListAsync(cancellationToken);

                foreach (var old in prior)
                {
                    old.IsDeleted = true;
                    old.DeletedAt = now;
                    old.UpdatedAt = now;
                }
            }

            var workingKey = ResolveWorkingKey(upload);
            var uploadTypeStr = upload.UploadType == UploadType.Combined ? "combined" : "individual";
            var modeStr = string.IsNullOrWhiteSpace(request.SegmentationMode)
                ? "automatic"
                : request.SegmentationMode.Trim().ToLowerInvariant();

            var aiResult = await aiClient.DetectAsync(
                new AiDetectFragmentsCommand(
                    upload.Id,
                    upload.ProjectId,
                    page.Id,
                    workingKey,
                    new AiSegmentationConfigPayload(
                        uploadTypeStr,
                        modeStr,
                        request.RemoveBackground,
                        request.DetectOverlappingPieces,
                        Math.Max(64, request.MinimumFragmentArea))),
                cancellationToken);

            upload.SegmentationOverlayStorageKey = aiResult.OverlayStorageKey;

            foreach (var artifact in aiResult.Fragments)
            {
                var code = FormatFragmentCode(page.PageNumber, nextSeq++);
                var entity = new Fragment
                {
                    Id = Guid.NewGuid(),
                    PageId = page.Id,
                    UploadId = upload.Id,
                    FragmentCode = code,
                    DetectionStatus = FragmentDetectionStatus.Detected,
                    LineageJson = JsonSerializer.Serialize(
                        new FragmentLineageDto("auto_detect", [], $"Mode={modeStr}, Bg={aiResult.BackgroundType}"),
                        CamelJson),
                    CreatedAt = now,
                    UpdatedAt = now
                };
                ApplyArtifactToFragment(entity, artifact, aiResult.AlgorithmVersion, now);
                dbContext.Fragments.Add(entity);
                createdFragments.Add(entity);
            }
        }

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = page.ProjectId,
            Action = "fragment.detected",
            EntityType = "document_page",
            EntityId = page.Id,
            MetadataJson = JsonSerializer.Serialize(new
            {
                UploadsProcessed = uploads.Count,
                FragmentsCreated = createdFragments.Count
            }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        logger.LogInformation(
            "Segmented {Count} fragments across {Uploads} uploads for page {PageId}",
            createdFragments.Count, uploads.Count, page.Id);

        return new DetectFragmentsResponse(
            page.Id,
            createdFragments.Select(MapToDto).ToList(),
            createdFragments.Count,
            uploads.Count);
    }

    private async Task<int> GetNextCodeSequenceAsync(Guid pageId, CancellationToken cancellationToken)
    {
        var existingCodes = await dbContext.Fragments
            .AsNoTracking()
            .Where(f => f.PageId == pageId)
            .Select(f => f.FragmentCode)
            .ToListAsync(cancellationToken);

        var maxSeq = 0;
        foreach (var code in existingCodes)
        {
            var dashIdx = code.LastIndexOf("-F", StringComparison.OrdinalIgnoreCase);
            if (dashIdx >= 0 && int.TryParse(code.AsSpan(dashIdx + 2), out var seq) && seq > maxSeq)
            {
                maxSeq = seq;
            }
        }

        return maxSeq + 1;
    }

    private static string FormatFragmentCode(int pageNumber, int sequence) =>
        $"P{pageNumber:D2}-F{sequence:D4}";

    private static string ResolveWorkingKey(Upload upload) =>
        !string.IsNullOrWhiteSpace(upload.PreprocessingResult?.WorkingStorageKey)
            ? upload.PreprocessingResult.WorkingStorageKey
            : (!string.IsNullOrWhiteSpace(upload.WorkingStorageKey) ? upload.WorkingStorageKey : upload.StorageKey);

    private static void ApplyArtifactToFragment(
        Fragment fragment,
        AiStoredFragmentArtifact artifact,
        string algorithmVersion,
        DateTimeOffset now)
    {
        var m = artifact.Metadata;
        fragment.ImageStorageKey = artifact.ImageStorageKey;
        fragment.MaskStorageKey = artifact.MaskStorageKey;
        fragment.SourceX = m.BoundingBox.X;
        fragment.SourceY = m.BoundingBox.Y;
        fragment.SourceWidth = m.BoundingBox.Width;
        fragment.SourceHeight = m.BoundingBox.Height;
        fragment.Width = m.CropWidth;
        fragment.Height = m.CropHeight;
        fragment.RotationHint = m.RotationHint;
        fragment.QualityScore = m.QualityScore;
        fragment.EdgeType = ParseEdgeType(m.EdgeType);
        fragment.IsTouchingSplit = m.IsTouchingSplit;
        fragment.IsOverlappingSuspect = m.IsOverlappingSuspect;
        fragment.AlgorithmVersion = algorithmVersion;
        fragment.BoundaryJson = JsonSerializer.Serialize(
            new StoredBoundaryPayload(m.SourcePolygon, m.LocalPolygon, m.AreaPx, m.PerimeterPx),
            CamelJson);
        fragment.TransformJson = JsonSerializer.Serialize(
            new FragmentTransformDto(m.SourceToFragmentMatrix, m.FragmentToSourceMatrix),
            CamelJson);
        fragment.UpdatedAt = now;
    }

    private static EdgeType ParseEdgeType(string? raw) => (raw ?? "").Trim().ToLowerInvariant() switch
    {
        "straight" => EdgeType.Straight,
        "irregular" => EdgeType.Irregular,
        "mixed" => EdgeType.Mixed,
        _ => EdgeType.Unknown
    };

    private static StoredBoundaryPayload DeserializeBoundary(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new StoredBoundaryPayload([], [], 0, 0);
        }

        return JsonSerializer.Deserialize<StoredBoundaryPayload>(json, CamelJson)
            ?? new StoredBoundaryPayload([], [], 0, 0);
    }

    private sealed record FragmentFeatureOcrSummary(double MeanConfidence);
    private sealed record FragmentFeatureQualitySummary(double FeatureQualityScore);

    private static FragmentDetailDto MapToDto(Fragment f)
    {
        var boundary = DeserializeBoundary(f.BoundaryJson);
        var transform = string.IsNullOrWhiteSpace(f.TransformJson) || f.TransformJson == "{}"
            ? new FragmentTransformDto([[1, 0, 0], [0, 1, 0], [0, 0, 1]], [[1, 0, 0], [0, 1, 0], [0, 0, 1]])
            : (JsonSerializer.Deserialize<FragmentTransformDto>(f.TransformJson, CamelJson)
                ?? new FragmentTransformDto([[1, 0, 0], [0, 1, 0], [0, 0, 1]], [[1, 0, 0], [0, 1, 0], [0, 0, 1]]));
        var lineage = string.IsNullOrWhiteSpace(f.LineageJson)
            ? null
            : JsonSerializer.Deserialize<FragmentLineageDto>(f.LineageJson, CamelJson);

        var latestFeature = f.Features?
            .OrderByDescending(ff => ff.UpdatedAt)
            .FirstOrDefault();

        string? ocrPreview = null;
        double? ocrConfidence = null;
        double? featureQualityScore = null;
        if (latestFeature is not null)
        {
            if (!string.IsNullOrWhiteSpace(latestFeature.OcrText))
            {
                var singleLine = latestFeature.OcrText.Replace('\n', ' ').Trim();
                ocrPreview = singleLine.Length > 120 ? $"{singleLine[..117]}..." : singleLine;
            }
            if (!string.IsNullOrWhiteSpace(latestFeature.OcrDataJson))
            {
                ocrConfidence = JsonSerializer.Deserialize<FragmentFeatureOcrSummary>(latestFeature.OcrDataJson, CamelJson)?.MeanConfidence;
            }
            if (!string.IsNullOrWhiteSpace(latestFeature.QualityIndicatorsJson))
            {
                featureQualityScore = JsonSerializer.Deserialize<FragmentFeatureQualitySummary>(latestFeature.QualityIndicatorsJson, CamelJson)?.FeatureQualityScore;
            }
        }

        return new FragmentDetailDto(
            f.Id,
            f.PageId,
            f.UploadId,
            f.FragmentCode,
            f.EdgeType,
            f.DetectionStatus,
            f.SourceX,
            f.SourceY,
            f.SourceWidth,
            f.SourceHeight,
            f.Width ?? f.SourceWidth,
            f.Height ?? f.SourceHeight,
            boundary.AreaPx,
            boundary.PerimeterPx,
            f.RotationHint,
            f.QualityScore,
            f.IsTouchingSplit,
            f.IsOverlappingSuspect,
            !string.IsNullOrWhiteSpace(f.MaskStorageKey),
            f.AlgorithmVersion,
            boundary.SourcePolygon,
            boundary.LocalPolygon,
            transform,
            lineage,
            f.CreatedAt,
            f.UpdatedAt,
            latestFeature is not null,
            ocrPreview,
            ocrConfidence,
            featureQualityScore);
    }
}
