using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Entities;
using PaperRebuild.Domain.Enums;
using PaperRebuild.Domain.Exceptions;
using PaperRebuild.Infrastructure.Options;
using PaperRebuild.Infrastructure.Persistence;

namespace PaperRebuild.Infrastructure.Projects;

public sealed class MultiPageService(
    PaperRebuildDbContext dbContext,
    IResourceOwnershipService ownershipService,
    IFeatureExtractionService featureService,
    IAiMultiPageClient aiClient,
    IOptions<AiServiceOptions> aiOptions,
    ICorrelationIdAccessor correlationIdAccessor,
    TimeProvider timeProvider) : IMultiPageService
{
    public async Task<MultiPageIntelligenceDto> AnalyzeProjectAsync(
        Guid userId,
        Guid projectId,
        AnalyzeMultiPageRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureProjectOwnerAsync(projectId, userId, cancellationToken);

        var project = await dbContext.Projects
            .Include(p => p.Pages.OrderBy(pg => pg.PageNumber))
            .SingleAsync(p => p.Id == projectId, cancellationToken);

        var pages = project.Pages.OrderBy(p => p.PageNumber).ToList();
        var pageNumbers = pages.ToDictionary(p => p.Id, p => p.PageNumber);

        var activeFragments = await dbContext.Fragments
            .Include(f => f.Features)
            .Where(f => !f.IsDeleted && f.Page.ProjectId == projectId)
            .OrderBy(f => f.Page.PageNumber)
            .ThenBy(f => f.FragmentCode)
            .ToListAsync(cancellationToken);

        if (activeFragments.Count > aiOptions.Value.MaxFragmentsPerJob)
        {
            throw new DomainValidationException(
                $"Fragment count {activeFragments.Count} exceeds maximum limit of {aiOptions.Value.MaxFragmentsPerJob}.");
        }

        var payloads = new List<AiMultiPageFragmentPayload>(activeFragments.Count);
        foreach (var frag in activeFragments)
        {
            var feat = frag.Features.OrderByDescending(ff => ff.UpdatedAt).FirstOrDefault();
            FragmentFeatureDetailDto? detail = null;
            if (feat is not null)
            {
                detail = await featureService.GetFragmentFeaturesAsync(userId, frag.Id, feat.FeatureVersion, cancellationToken);
            }
            else
            {
                detail = await featureService.ExtractForFragmentAsync(
                    userId, frag.Id, new ExtractFeaturesRequest(), cancellationToken);
            }

            var h = Math.Max(1, detail.Geometry.Height > 0 ? detail.Geometry.Height : (frag.Height ?? 200));
            var w = Math.Max(1, detail.Geometry.Width > 0 ? detail.Geometry.Width : (frag.Width ?? 200));

            var ocrLines = detail.Ocr?.Boxes?.Select(b =>
            {
                var cy = b.Center.Count >= 2 ? b.Center[1] : h * 0.5;
                var yr = Math.Clamp(cy / Math.Max(h, 1.0), 0.0, 1.0);
                return new AiMultiPageOcrLineHint(b.Text, Math.Clamp(b.Confidence, 0.0, 1.0), yr);
            }).ToList() ?? [];

            payloads.Add(new AiMultiPageFragmentPayload(
                frag.Id.ToString(),
                frag.FragmentCode,
                frag.PageId.ToString(),
                pageNumbers.TryGetValue(frag.PageId, out var pnum) ? pnum : null,
                w,
                h,
                Math.Max(1.0, detail.Geometry.AreaPx),
                detail.Visual.LabMean.Count >= 3 ? detail.Visual.LabMean : [230.0, 128.0, 128.0],
                detail.Visual.RgbHistogram24,
                detail.Visual.TextureHistogram8,
                detail.Geometry.PrincipalOrientationDeg,
                Math.Clamp(detail.Visual.InkCoverageRatio, 0.0, 1.0),
                detail.Visual.HorizontalLineCount,
                detail.Visual.VerticalLineCount,
                detail.Visual.DiagramStrokeDensity,
                detail.Ocr?.RecognizedText ?? detail.OcrText ?? string.Empty,
                ocrLines));
        }

        var isSinglePage = project.PageMode == PageMode.Single;
        var aiRes = await aiClient.AnalyzeAsync(
            new AiMultiPageCommand(
                payloads,
                new AiMultiPageConfigPayload(
                    Math.Clamp(request.MinAssignmentConfidence, 0.1, 0.95),
                    Math.Clamp(request.MinClusterSimilarity, 0.1, 0.95),
                    isSinglePage ? 1 : request.TargetPageCount,
                    !isSinglePage && request.AllowFrontBackDetection,
                    isSinglePage)),
            cancellationToken);

        // Map cluster indices onto existing project pages in sequence where available
        var orderedPages = pages.ToList();
        var clusterToPageId = new Dictionary<int, Guid>();
        foreach (var cl in aiRes.Clusters)
        {
            if (cl.SuggestedOrder >= 1 && cl.SuggestedOrder <= orderedPages.Count)
            {
                clusterToPageId[cl.SuggestedOrder] = orderedPages[cl.SuggestedOrder - 1].Id;
            }
        }

        var mappedClusters = aiRes.Clusters.Select(cl => cl with
        {
            MappedPageId = clusterToPageId.TryGetValue(cl.SuggestedOrder, out var pid) ? pid : null
        }).ToList();

        var mappedAssignments = aiRes.Assignments.Select(a => a with
        {
            SuggestedPageId = a.SuggestedPageIndex.HasValue && clusterToPageId.TryGetValue(a.SuggestedPageIndex.Value, out var pid)
                ? pid
                : null
        }).ToList();

        var mappedUnassigned = aiRes.UnassignedFragments.Select(a => a with { SuggestedPageId = null }).ToList();

        var pageDtos = orderedPages.Select(MapPage).ToList();
        return new MultiPageIntelligenceDto(
            aiRes.AlgorithmVersion,
            projectId,
            project.PageMode,
            mappedClusters,
            mappedAssignments,
            mappedUnassigned,
            aiRes.DetectedPatterns,
            aiRes.FrontBackLinks,
            aiRes.Diagnostics,
            pageDtos,
            aiRes.ProcessingMs);
    }

    public async Task<ApplyMultiPageGroupingResponse> ApplyGroupingAsync(
        Guid userId,
        Guid projectId,
        ApplyMultiPageGroupingRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureProjectOwnerAsync(projectId, userId, cancellationToken);

        var project = await dbContext.Projects
            .Include(p => p.Pages)
            .SingleAsync(p => p.Id == projectId, cancellationToken);

        if (project.PageMode == PageMode.Single)
        {
            var distinctTargets = request.Assignments
                .Where(a => a.TargetPageId.HasValue)
                .Select(a => a.TargetPageId!.Value)
                .Distinct()
                .ToList();
            if (distinctTargets.Count > 1 || (request.OrderedPageIds?.Count ?? 0) > 1)
            {
                throw new DomainValidationException(
                    "Single-page projects preserve single-page grouping and cannot split fragments across multiple pages.");
            }
        }

        var pageIds = project.Pages.Select(p => p.Id).ToHashSet();
        var fragMap = await dbContext.Fragments
            .Where(f => !f.IsDeleted && f.Page.ProjectId == projectId)
            .ToDictionaryAsync(f => f.Id, cancellationToken);

        var existingCodesByPage = fragMap.Values
            .GroupBy(f => f.PageId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.FragmentCode).ToHashSet(StringComparer.OrdinalIgnoreCase));

        var now = timeProvider.GetUtcNow();
        var reassignedCount = 0;
        var unassignedKeptCount = 0;

        foreach (var item in request.Assignments)
        {
            if (!fragMap.TryGetValue(item.FragmentId, out var frag))
            {
                throw new NotFoundException("Fragment", item.FragmentId);
            }

            if (!item.TargetPageId.HasValue)
            {
                unassignedKeptCount++;
                continue;
            }

            if (!pageIds.Contains(item.TargetPageId.Value))
            {
                throw new DomainValidationException(
                    $"Target page '{item.TargetPageId.Value}' does not belong to project '{projectId}'.");
            }

            if (frag.PageId != item.TargetPageId.Value)
            {
                var oldCode = frag.FragmentCode;
                var targetSet = existingCodesByPage.TryGetValue(item.TargetPageId.Value, out var s)
                    ? s
                    : existingCodesByPage[item.TargetPageId.Value] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                if (targetSet.Contains(oldCode))
                {
                    var nextIndex = targetSet.Count + 1;
                    while (targetSet.Contains($"F{nextIndex:D3}"))
                    {
                        nextIndex++;
                    }
                    frag.FragmentCode = $"F{nextIndex:D3}";
                }

                existingCodesByPage[frag.PageId].Remove(oldCode);
                targetSet.Add(frag.FragmentCode);
                frag.PageId = item.TargetPageId.Value;
                frag.UpdatedAt = now;
                reassignedCount++;
            }
        }

        // Apply deterministic page sequence reorder safely via non-conflicting positive temp numbering (>= 1 constraint)
        if (request.OrderedPageIds is { Count: > 0 })
        {
            if (request.OrderedPageIds.Count != project.Pages.Count ||
                request.OrderedPageIds.Distinct().Count() != project.Pages.Count ||
                request.OrderedPageIds.Any(id => !pageIds.Contains(id)))
            {
                throw new DomainValidationException(
                    "OrderedPageIds must contain every page in the project exactly once.");
            }

            var pageMap = project.Pages.ToDictionary(p => p.Id);
            var tempBase = Math.Max(project.Pages.Max(p => p.PageNumber), project.Pages.Count) + 1000;
            for (var i = 0; i < request.OrderedPageIds.Count; i++)
            {
                pageMap[request.OrderedPageIds[i]].PageNumber = tempBase + i + 1;
            }
            await dbContext.SaveChangesAsync(cancellationToken);

            for (var i = 0; i < request.OrderedPageIds.Count; i++)
            {
                var pg = pageMap[request.OrderedPageIds[i]];
                pg.PageNumber = i + 1;
                pg.UpdatedAt = now;
            }
        }

        project.UpdatedAt = now;
        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = projectId,
            Action = "multipage.grouping_applied",
            EntityType = "project",
            EntityId = projectId,
            CorrelationId = correlationIdAccessor.CorrelationId,
            MetadataJson = JsonSerializer.Serialize(new
            {
                reassignedCount,
                unassignedKeptCount,
                reorderedPages = request.OrderedPageIds?.Count ?? 0
            }),
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);

        var updatedPages = await dbContext.DocumentPages
            .AsNoTracking()
            .Where(p => p.ProjectId == projectId)
            .OrderBy(p => p.PageNumber)
            .Select(p => MapPage(p))
            .ToListAsync(cancellationToken);

        return new ApplyMultiPageGroupingResponse(
            projectId,
            reassignedCount,
            unassignedKeptCount,
            updatedPages);
    }

    private static DocumentPageDto MapPage(DocumentPage p) =>
        new(p.Id, p.ProjectId, p.PageNumber, p.PageSize, p.Width, p.Height, p.Status, p.CreatedAt, p.UpdatedAt);
}
