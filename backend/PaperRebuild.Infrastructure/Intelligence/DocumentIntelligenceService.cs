using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Entities;
using PaperRebuild.Domain.Enums;
using PaperRebuild.Domain.Exceptions;
using PaperRebuild.Infrastructure.Persistence;
using PaperRebuild.Infrastructure.Reconstruction;

namespace PaperRebuild.Infrastructure.Intelligence;

public sealed class DocumentIntelligenceService(
    PaperRebuildDbContext dbContext,
    IResourceOwnershipService ownershipService,
    IFeatureExtractionService featureService,
    IOriginalRenderService renderService,
    IAiDocumentIntelligenceClient aiClient,
    ICorrelationIdAccessor correlationIdAccessor,
    TimeProvider timeProvider) : IDocumentIntelligenceService
{
    private const string CurrentIntelligenceVersion = "1.0.0";
    private static readonly JsonSerializerOptions CamelJson = ReconstructionVersionMapper.CamelJson;

    public async Task<PageDocumentIntelligenceDto> ExtractPageAsync(
        Guid userId,
        Guid projectId,
        Guid pageId,
        ExtractPageIntelligenceRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureProjectOwnerAsync(projectId, userId, cancellationToken);
        await ownershipService.EnsurePageOwnerAsync(pageId, userId, cancellationToken);

        var page = await dbContext.DocumentPages
            .AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == pageId && p.ProjectId == projectId, cancellationToken)
            ?? throw new NotFoundException("DocumentPage", pageId);

        ReconstructionVersion? version;
        if (request.VersionId.HasValue)
        {
            version = await dbContext.ReconstructionVersions
                .AsNoTracking()
                .Include(v => v.Job)
                .Include(v => v.Placements)
                .SingleOrDefaultAsync(v => v.Id == request.VersionId.Value && v.Job.PageId == pageId, cancellationToken)
                ?? throw new NotFoundException("ReconstructionVersion", request.VersionId.Value);
        }
        else
        {
            version = await dbContext.ReconstructionVersions
                .AsNoTracking()
                .Include(v => v.Job)
                .Include(v => v.Placements)
                .Where(v => v.Job.PageId == pageId)
                .OrderByDescending(v => v.VersionNumber)
                .ThenByDescending(v => v.CreatedAt)
                .FirstOrDefaultAsync(cancellationToken);
        }

        var placementsByFragment = version?.Placements.ToDictionary(p => p.FragmentId)
            ?? new Dictionary<Guid, FragmentPlacement>();

        var fragments = await dbContext.Fragments
            .Include(f => f.Features)
            .Where(f => f.PageId == pageId && !f.IsDeleted)
            .OrderBy(f => f.FragmentCode)
            .ToListAsync(cancellationToken);

        var aiFragments = new List<AiPositionedFragmentOcrPayload>(fragments.Count);
        foreach (var frag in fragments)
        {
            var existingFeat = frag.Features.OrderByDescending(ff => ff.UpdatedAt).FirstOrDefault();
            var detail = (request.ForceFeatureExtraction || existingFeat is null)
                ? await featureService.ExtractForFragmentAsync(
                    userId, frag.Id, new ExtractFeaturesRequest(Force: request.ForceFeatureExtraction), cancellationToken)
                : await featureService.GetFragmentFeaturesAsync(userId, frag.Id, existingFeat.FeatureVersion, cancellationToken);

            placementsByFragment.TryGetValue(frag.Id, out var placement);
            aiFragments.Add(new AiPositionedFragmentOcrPayload(
                frag.Id.ToString(),
                frag.FragmentCode,
                placement?.X ?? frag.SourceX,
                placement?.Y ?? frag.SourceY,
                placement?.Rotation ?? 0.0,
                placement?.Scale ?? 1.0,
                frag.Width ?? frag.SourceWidth,
                frag.Height ?? frag.SourceHeight,
                detail.Ocr?.RecognizedText ?? string.Empty,
                detail.Ocr?.Boxes ?? Array.Empty<OcrTextBoxDto>(),
                detail.Visual?.LineContinuityAnchors ?? Array.Empty<LineAnchorDto>(),
                detail.Visual?.HorizontalLineCount ?? 0,
                detail.Visual?.VerticalLineCount ?? 0,
                detail.Visual?.DiagramStrokeDensity ?? 0.0));
        }

        var existingIntel = await dbContext.DocumentPageIntelligences
            .Include(i => i.TextRegions)
            .SingleOrDefaultAsync(i => i.PageId == pageId, cancellationToken);

        var priorCorrections = new Dictionary<string, IReadOnlyList<string?>>(StringComparer.Ordinal);
        var priorMeta = new Dictionary<string, (Guid? CorrectedBy, DateTimeOffset? CorrectedAt)>(StringComparer.Ordinal);
        if (existingIntel is not null)
        {
            foreach (var reg in existingIntel.TextRegions.Where(r => r.IsUserCorrected))
            {
                priorCorrections[reg.ExternalRegionId] = [reg.DisplayText, reg.CorrectionNote];
                priorMeta[reg.ExternalRegionId] = (reg.CorrectedByUserId, reg.CorrectedAt);
            }
        }

        var aiResult = await aiClient.ExtractPageAsync(
            new AiExtractPageIntelligenceCommand(
                page.Id.ToString(),
                page.PageNumber,
                aiFragments,
                priorCorrections),
            cancellationToken);

        var now = timeProvider.GetUtcNow();
        if (existingIntel is null)
        {
            existingIntel = new DocumentPageIntelligence
            {
                Id = Guid.NewGuid(),
                ProjectId = projectId,
                PageId = pageId,
                CreatedAt = now
            };
            dbContext.DocumentPageIntelligences.Add(existingIntel);
        }
        else
        {
            dbContext.DocumentTextRegions.RemoveRange(existingIntel.TextRegions);
        }

        existingIntel.VersionId = version?.Id;
        existingIntel.AlgorithmVersion = aiResult.AlgorithmVersion;
        existingIntel.Category = aiResult.Categorization.Category;
        existingIntel.CategoryConfidence = aiResult.Categorization.Confidence;
        existingIntel.IsCategoryAdvisory = aiResult.Categorization.IsAdvisoryOnly;
        existingIntel.CategoryKeywordsJson = JsonSerializer.Serialize(aiResult.Categorization.KeywordsMatched, CamelJson);
        existingIntel.CategoryExplanation = aiResult.Categorization.Explanation;
        existingIntel.TablesJson = JsonSerializer.Serialize(aiResult.ExtractedTables, CamelJson);
        existingIntel.FullPageText = aiResult.FullPageText;
        existingIntel.OriginalPixelsNote = aiResult.OriginalPixelsNote;
        existingIntel.ProcessingMs = aiResult.ProcessingMs;
        existingIntel.UpdatedAt = now;

        var newRegions = new List<DocumentTextRegion>(aiResult.TextRegions.Count);
        foreach (var reg in aiResult.TextRegions)
        {
            if (!Guid.TryParse(reg.FragmentId, out var parsedFragId))
            {
                continue;
            }

            priorMeta.TryGetValue(reg.RegionId, out var meta);
            var entity = new DocumentTextRegion
            {
                Id = Guid.NewGuid(),
                IntelligenceId = existingIntel.Id,
                ProjectId = projectId,
                PageId = pageId,
                PageNumber = reg.PageNumber,
                FragmentId = parsedFragId,
                FragmentCode = reg.FragmentCode,
                ExternalRegionId = reg.RegionId,
                OcrText = reg.OcrText,
                DisplayText = reg.DisplayText,
                Confidence = reg.Confidence,
                PageX = reg.PageX,
                PageY = reg.PageY,
                PageWidth = reg.PageWidth,
                PageHeight = reg.PageHeight,
                IsUserCorrected = reg.IsUserCorrected,
                CorrectionNote = reg.CorrectionNote,
                CorrectedByUserId = reg.IsUserCorrected ? meta.CorrectedBy : null,
                CorrectedAt = reg.IsUserCorrected ? meta.CorrectedAt : null,
                SourceLayer = string.IsNullOrWhiteSpace(reg.SourceLayer) ? "ocr_transcription_derived" : reg.SourceLayer,
                CreatedAt = now,
                UpdatedAt = now
            };
            newRegions.Add(entity);
            dbContext.DocumentTextRegions.Add(entity);
        }

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = projectId,
            Action = "intelligence.page_extracted",
            EntityType = "document_page",
            EntityId = pageId,
            MetadataJson = JsonSerializer.Serialize(new
            {
                pageNumber = page.PageNumber,
                regionCount = newRegions.Count,
                tableCount = aiResult.ExtractedTables.Count,
                category = aiResult.Categorization.Category
            }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        return MapIntelligenceDto(existingIntel, page.PageNumber, newRegions);
    }

    public async Task<PageDocumentIntelligenceDto> GetPageIntelligenceAsync(
        Guid userId,
        Guid projectId,
        Guid pageId,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureProjectReadAccessAsync(projectId, userId, cancellationToken);

        var page = await dbContext.DocumentPages
            .AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == pageId && p.ProjectId == projectId, cancellationToken)
            ?? throw new NotFoundException("DocumentPage", pageId);

        var intel = await dbContext.DocumentPageIntelligences
            .AsNoTracking()
            .Include(i => i.TextRegions)
            .SingleOrDefaultAsync(i => i.PageId == pageId && i.ProjectId == projectId, cancellationToken)
            ?? throw new NotFoundException("DocumentPageIntelligence", pageId);

        return MapIntelligenceDto(intel, page.PageNumber, intel.TextRegions.ToList());
    }

    public async Task<PageOcrTextRegionDto> CorrectTextRegionAsync(
        Guid userId,
        Guid projectId,
        Guid regionRecordId,
        CorrectTextRegionRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureProjectOwnerAsync(projectId, userId, cancellationToken);

        var trimmedText = (request.CorrectedText ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmedText))
        {
            throw new DomainValidationException("Corrected text cannot be empty.");
        }

        var region = await dbContext.DocumentTextRegions
            .Include(r => r.Intelligence)
            .ThenInclude(i => i.TextRegions)
            .SingleOrDefaultAsync(r => r.Id == regionRecordId && r.ProjectId == projectId, cancellationToken)
            ?? throw new NotFoundException("DocumentTextRegion", regionRecordId);

        var now = timeProvider.GetUtcNow();
        // Preserve OcrText strictly untouched; only update derived searchable DisplayText.
        region.DisplayText = trimmedText;
        region.IsUserCorrected = true;
        region.CorrectionNote = string.IsNullOrWhiteSpace(request.CorrectionNote) ? null : request.CorrectionNote.Trim();
        region.CorrectedByUserId = userId;
        region.CorrectedAt = now;
        region.UpdatedAt = now;

        var intel = region.Intelligence;
        intel.UpdatedAt = now;
        intel.FullPageText = string.Join(
            '\n',
            intel.TextRegions
                .OrderBy(r => r.PageY)
                .ThenBy(r => r.PageX)
                .Select(r => r.DisplayText)
                .Where(t => !string.IsNullOrWhiteSpace(t)));

        intel.TablesJson = UpdateTablesJsonWithRegionCorrection(intel.TablesJson, region);

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = projectId,
            Action = "intelligence.ocr_region_corrected",
            EntityType = "document_text_region",
            EntityId = region.Id,
            MetadataJson = JsonSerializer.Serialize(new
            {
                regionId = region.ExternalRegionId,
                pageId = region.PageId,
                pageNumber = region.PageNumber,
                originalOcrText = region.OcrText,
                correctedDisplayText = region.DisplayText
            }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = now
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        return MapRegionDto(region);
    }

    public async Task<ProjectSearchResponse> SearchProjectAsync(
        Guid userId,
        Guid projectId,
        string query,
        int limit,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureProjectReadAccessAsync(projectId, userId, cancellationToken);

        var cleanQuery = (query ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(cleanQuery))
        {
            throw new DomainValidationException("Search query cannot be empty.");
        }

        var clippedLimit = Math.Clamp(limit, 1, 200);
        var regions = await dbContext.DocumentTextRegions
            .AsNoTracking()
            .Where(r => r.ProjectId == projectId)
            .OrderBy(r => r.PageNumber)
            .ThenBy(r => r.PageY)
            .ThenBy(r => r.PageX)
            .ToListAsync(cancellationToken);

        if (regions.Count == 0)
        {
            return new ProjectSearchResponse(
                CurrentIntelligenceVersion,
                projectId,
                cleanQuery,
                0,
                Array.Empty<ProjectSearchHitDto>(),
                0.0);
        }

        var regionIdByExternal = regions.ToDictionary(
            r => (r.PageId.ToString(), r.ExternalRegionId),
            r => r.Id);

        var aiResult = await aiClient.SearchRegionsAsync(
            new AiSearchRegionsCommand(
                projectId.ToString(),
                cleanQuery,
                regions.Select(ToAiRegion).ToList(),
                clippedLimit),
            cancellationToken);

        var hits = aiResult.Hits.Select(h =>
        {
            regionIdByExternal.TryGetValue((h.PageId, h.RegionId), out var dbRegionId);
            return new ProjectSearchHitDto(
                h.HitId,
                projectId,
                Guid.TryParse(h.PageId, out var pid) ? pid : Guid.Empty,
                h.PageNumber,
                dbRegionId,
                h.RegionId,
                Guid.TryParse(h.FragmentId, out var fid) ? fid : Guid.Empty,
                h.FragmentCode,
                h.Snippet,
                h.MatchedText,
                h.IsUserCorrected,
                h.SourceLayer,
                h.PageX,
                h.PageY,
                h.PageWidth,
                h.PageHeight,
                h.Score);
        }).ToList();

        return new ProjectSearchResponse(
            aiResult.AlgorithmVersion,
            projectId,
            aiResult.Query,
            aiResult.TotalHits,
            hits,
            aiResult.ProcessingMs);
    }

    public async Task<DocumentQaResponse> AskQuestionAsync(
        Guid userId,
        Guid projectId,
        AskProjectQuestionRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureProjectOwnerAsync(projectId, userId, cancellationToken);

        var cleanQuestion = (request.Question ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(cleanQuestion))
        {
            throw new DomainValidationException("Question cannot be empty.");
        }

        var intelQuery = dbContext.DocumentPageIntelligences
            .AsNoTracking()
            .Include(i => i.TextRegions)
            .Where(i => i.ProjectId == projectId);

        if (request.PageIds is { Count: > 0 })
        {
            intelQuery = intelQuery.Where(i => request.PageIds.Contains(i.PageId));
        }

        var intelligences = await intelQuery.ToListAsync(cancellationToken);
        var regions = intelligences
            .SelectMany(i => i.TextRegions)
            .OrderBy(r => r.PageNumber)
            .ThenBy(r => r.PageY)
            .ThenBy(r => r.PageX)
            .ToList();

        if (regions.Count == 0)
        {
            return new DocumentQaResponse(
                CurrentIntelligenceVersion,
                projectId,
                cleanQuestion,
                "No indexed OCR or user-corrected text regions exist for this project yet. Extract intelligence on one or more pages first.",
                Array.Empty<string>(),
                true,
                true,
                "Answer is grounded strictly in indexed OCR/user-corrected transcriptions paired with source page coordinates; original image pixels were not modified.",
                Array.Empty<GroundedCitationDto>(),
                0.0);
        }

        var tables = intelligences
            .SelectMany(i => DeserializeTables(i.TablesJson))
            .ToList();

        var aiResult = await aiClient.AnswerQuestionAsync(
            new AiDocumentQaCommand(
                projectId.ToString(),
                cleanQuestion,
                regions.Select(ToAiRegion).ToList(),
                tables),
            cancellationToken);

        var citations = aiResult.Citations.Select(c => new GroundedCitationDto(
            c.CitationId,
            Guid.TryParse(c.PageId, out var pid) ? pid : Guid.Empty,
            c.PageNumber,
            c.RegionId,
            Guid.TryParse(c.FragmentId, out var fid) ? fid : Guid.Empty,
            c.FragmentCode,
            c.QuotedText,
            c.PageX,
            c.PageY,
            c.PageWidth,
            c.PageHeight,
            c.Confidence,
            c.IsUserCorrected)).ToList();

        return new DocumentQaResponse(
            aiResult.AlgorithmVersion,
            projectId,
            aiResult.Question,
            aiResult.Answer,
            aiResult.SummaryLines,
            aiResult.Grounded,
            aiResult.NoUngroundedGeneration,
            aiResult.OcrVsPixelDisclaimer,
            citations,
            aiResult.ProcessingMs);
    }

    public async Task<SearchablePdfResponse> GenerateSearchablePdfAsync(
        Guid userId,
        Guid projectId,
        GenerateSearchablePdfRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureProjectOwnerAsync(projectId, userId, cancellationToken);

        var pagesQuery = dbContext.DocumentPages
            .AsNoTracking()
            .Where(p => p.ProjectId == projectId);

        if (request.PageIds is { Count: > 0 })
        {
            pagesQuery = pagesQuery.Where(p => request.PageIds.Contains(p.Id));
        }

        var orderedPages = await pagesQuery
            .OrderBy(p => p.PageNumber)
            .ToListAsync(cancellationToken);

        var pageInputs = new List<AiSearchablePdfPagePayload>();
        ReconstructionVersion? primaryVersion = null;
        DocumentPage? primaryPage = null;

        foreach (var page in orderedPages)
        {
            var latestVer = await dbContext.ReconstructionVersions
                .Include(v => v.Placements)
                .Where(v => v.Job.PageId == page.Id)
                .OrderByDescending(v => v.VersionNumber)
                .ThenByDescending(v => v.CreatedAt)
                .FirstOrDefaultAsync(cancellationToken);

            if (latestVer is null)
            {
                continue;
            }

            var imageKey = latestVer.OriginalOutputStorageKey;
            if (string.IsNullOrWhiteSpace(imageKey))
            {
                if (latestVer.Placements.Count == 0)
                {
                    continue;
                }

                var rendered = await renderService.RenderVersionAsync(
                    userId, latestVer.Id, new RenderOriginalRequest(), cancellationToken);
                latestVer = await dbContext.ReconstructionVersions
                    .AsNoTracking()
                    .SingleAsync(v => v.Id == rendered.RenderedVersion.VersionId, cancellationToken);
                imageKey = latestVer.OriginalOutputStorageKey;
            }

            if (string.IsNullOrWhiteSpace(imageKey))
            {
                continue;
            }

            primaryVersion ??= latestVer;
            primaryPage ??= page;

            var pageRegions = await dbContext.DocumentTextRegions
                .AsNoTracking()
                .Where(r => r.PageId == page.Id && r.ProjectId == projectId)
                .OrderBy(r => r.PageY)
                .ThenBy(r => r.PageX)
                .ToListAsync(cancellationToken);

            pageInputs.Add(new AiSearchablePdfPagePayload(
                page.Id.ToString(),
                page.PageNumber,
                latestVer.Id.ToString(),
                imageKey,
                pageRegions.Select(ToAiRegion).ToList()));
        }

        if (pageInputs.Count == 0 || primaryVersion is null || primaryPage is null)
        {
            throw new DomainValidationException(
                "No rendered original reconstruction pages are available to embed in a searchable PDF.");
        }

        var now = timeProvider.GetUtcNow();
        var exportId = Guid.NewGuid();
        var job = new ReconstructionJob
        {
            Id = Guid.NewGuid(),
            PageId = primaryPage.Id,
            JobType = "searchable_pdf",
            Status = JobStatus.Processing,
            ProgressPercent = 30,
            CurrentStage = "embedding_searchable_text_layer",
            ConfigJson = JsonSerializer.Serialize(request, CamelJson),
            AlgorithmVersion = CurrentIntelligenceVersion,
            CorrelationId = correlationIdAccessor.CorrelationId,
            StartedAt = now,
            CreatedAt = now
        };
        dbContext.ReconstructionJobs.Add(job);

        var exported = new ExportedFile
        {
            Id = exportId,
            ProjectId = projectId,
            VersionId = primaryVersion.Id,
            JobId = job.Id,
            Format = ExportFormat.Pdf,
            OutputType = ExportOutputType.Original,
            Status = JobStatus.Processing,
            StorageKey = string.Empty,
            FileName = string.Empty,
            ContentType = "application/pdf",
            FileSizeBytes = 0,
            SettingsJson = JsonSerializer.Serialize(new { searchablePdf = true, dpi = Math.Clamp(request.Dpi, 72, 600) }, CamelJson),
            CreatedAt = now
        };
        dbContext.ExportedFiles.Add(exported);
        await dbContext.SaveChangesAsync(cancellationToken);

        AiSearchablePdfResult aiResult;
        try
        {
            aiResult = await aiClient.GenerateSearchablePdfAsync(
                new AiGenerateSearchablePdfCommand(
                    projectId.ToString(),
                    exportId.ToString(),
                    pageInputs,
                    Math.Clamp(request.Dpi, 72, 600)),
                cancellationToken);
        }
        catch (DomainException ex)
        {
            var failAt = timeProvider.GetUtcNow();
            job.Status = JobStatus.Failed;
            job.ErrorCode = ex.ErrorCode;
            job.ErrorMessage = ex.Message;
            job.CompletedAt = failAt;
            exported.Status = JobStatus.Failed;
            exported.ErrorMessage = ex.Message;
            await dbContext.SaveChangesAsync(cancellationToken);
            throw;
        }

        var completedAt = timeProvider.GetUtcNow();
        exported.StorageKey = aiResult.OutputStorageKey;
        exported.FileName = aiResult.FileName;
        exported.ContentType = "application/pdf";
        exported.FileSizeBytes = aiResult.FileSizeBytes;
        exported.Sha256Hash = aiResult.FileSha256;
        exported.Status = JobStatus.Completed;
        exported.SettingsJson = JsonSerializer.Serialize(new
        {
            searchablePdf = true,
            pageCount = aiResult.PageCount,
            indexedRegionCount = aiResult.IndexedRegionCount,
            originalImageLayerPreserved = aiResult.OriginalImageLayerPreserved,
            dpi = Math.Clamp(request.Dpi, 72, 600)
        }, CamelJson);

        job.Status = JobStatus.Completed;
        job.ProgressPercent = 100;
        job.CurrentStage = "completed";
        job.CompletedAt = completedAt;

        dbContext.AuditEvents.Add(new AuditEvent
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = projectId,
            Action = "intelligence.searchable_pdf_generated",
            EntityType = "exported_file",
            EntityId = exportId,
            MetadataJson = JsonSerializer.Serialize(new
            {
                fileName = exported.FileName,
                pageCount = aiResult.PageCount,
                indexedRegionCount = aiResult.IndexedRegionCount,
                sha256 = aiResult.FileSha256
            }, CamelJson),
            CorrelationId = correlationIdAccessor.CorrelationId,
            CreatedAt = completedAt
        });

        await dbContext.SaveChangesAsync(cancellationToken);

        return new SearchablePdfResponse(
            exportId,
            projectId,
            primaryVersion.Id,
            exported.FileName,
            exported.ContentType,
            exported.FileSizeBytes,
            exported.Sha256Hash,
            aiResult.PageCount,
            aiResult.IndexedRegionCount,
            aiResult.OriginalImageLayerPreserved,
            aiResult.ProcessingMs,
            completedAt);
    }

    private static PageDocumentIntelligenceDto MapIntelligenceDto(
        DocumentPageIntelligence intel,
        int pageNumber,
        List<DocumentTextRegion> regions)
    {
        var keywords = JsonSerializer.Deserialize<List<string>>(intel.CategoryKeywordsJson, CamelJson) ?? [];
        var tables = DeserializeTables(intel.TablesJson);
        return new PageDocumentIntelligenceDto(
            intel.Id,
            intel.AlgorithmVersion,
            intel.ProjectId,
            intel.PageId,
            pageNumber,
            intel.VersionId,
            regions.OrderBy(r => r.PageY).ThenBy(r => r.PageX).Select(MapRegionDto).ToList(),
            tables,
            new DocumentCategorizationSuggestionDto(
                intel.Category,
                intel.CategoryConfidence,
                intel.IsCategoryAdvisory,
                keywords,
                intel.CategoryExplanation),
            intel.FullPageText,
            intel.OriginalPixelsNote,
            intel.ProcessingMs,
            intel.UpdatedAt);
    }

    private static PageOcrTextRegionDto MapRegionDto(DocumentTextRegion r) => new(
        r.Id,
        r.ExternalRegionId,
        r.FragmentId,
        r.FragmentCode,
        r.PageId,
        r.PageNumber,
        r.OcrText,
        r.DisplayText,
        r.Confidence,
        r.PageX,
        r.PageY,
        r.PageWidth,
        r.PageHeight,
        r.IsUserCorrected,
        r.CorrectionNote,
        r.CorrectedAt,
        r.SourceLayer,
        true);

    private static AiPageOcrTextRegionPayload ToAiRegion(DocumentTextRegion r) => new(
        r.ExternalRegionId,
        r.FragmentId.ToString(),
        r.FragmentCode,
        r.PageId.ToString(),
        r.PageNumber,
        r.OcrText,
        r.DisplayText,
        r.Confidence,
        r.PageX,
        r.PageY,
        r.PageWidth,
        r.PageHeight,
        r.IsUserCorrected,
        r.CorrectionNote,
        r.SourceLayer,
        true);

    private static List<ExtractedTableRecordDto> DeserializeTables(string tablesJson)
    {
        if (string.IsNullOrWhiteSpace(tablesJson))
        {
            return [];
        }

        return JsonSerializer.Deserialize<List<ExtractedTableRecordDto>>(tablesJson, CamelJson) ?? [];
    }

    private static string UpdateTablesJsonWithRegionCorrection(string tablesJson, DocumentTextRegion region)
    {
        var tables = DeserializeTables(tablesJson);
        if (tables.Count == 0)
        {
            return tablesJson;
        }

        var updatedTables = new List<ExtractedTableRecordDto>(tables.Count);
        var fragStr = region.FragmentId.ToString();

        foreach (var tbl in tables)
        {
            var updatedCells = new List<ExtractedTableCellDto>(tbl.Cells.Count);
            var tableModified = false;

            foreach (var cell in tbl.Cells)
            {
                var matchesRegion = string.Equals(cell.SourceFragmentId, fragStr, StringComparison.OrdinalIgnoreCase)
                    && Math.Abs(cell.PageX - region.PageX) <= 1.5
                    && Math.Abs(cell.PageY - region.PageY) <= 1.5;

                if (matchesRegion)
                {
                    tableModified = true;
                    updatedCells.Add(cell with { Text = region.DisplayText });
                }
                else
                {
                    updatedCells.Add(cell);
                }
            }

            if (!tableModified)
            {
                updatedTables.Add(tbl);
                continue;
            }

            var grid = new string[tbl.RowCount, tbl.ColCount];
            for (var r = 0; r < tbl.RowCount; r++)
            {
                for (var c = 0; c < tbl.ColCount; c++)
                {
                    grid[r, c] = string.Empty;
                }
            }

            foreach (var c in updatedCells)
            {
                if (c.RowIndex >= 0 && c.RowIndex < tbl.RowCount && c.ColIndex >= 0 && c.ColIndex < tbl.ColCount)
                {
                    grid[c.RowIndex, c.ColIndex] = c.Text;
                }
            }

            var lines = new List<string>(tbl.RowCount);
            for (var r = 0; r < tbl.RowCount; r++)
            {
                var rowVals = new List<string>(tbl.ColCount);
                for (var c = 0; c < tbl.ColCount; c++)
                {
                    var val = grid[r, c].Replace("\"", "\"\"");
                    rowVals.Add(val.Contains(',') || val.Contains('"') ? $"\"{val}\"" : val);
                }
                lines.Add(string.Join(",", rowVals));
            }

            updatedTables.Add(tbl with
            {
                Cells = updatedCells,
                CsvPreview = string.Join("\n", lines)
            });
        }

        return JsonSerializer.Serialize(updatedTables, CamelJson);
    }

    // Ollama (Option 2) service methods disabled for now — uncomment to re-enable:
    /*
    public Task<LocalLlmStatusResponse> GetLocalLlmStatusAsync(
        string? modelOverride,
        CancellationToken cancellationToken)
        => aiClient.GetLocalLlmStatusAsync(modelOverride, cancellationToken);

    public async Task<LocalTextRecoveryResponse> RecoverPageTextAsync(
        Guid userId,
        Guid projectId,
        Guid pageId,
        RecoverTextRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsureProjectReadAccessAsync(projectId, userId, cancellationToken);

        var page = await dbContext.DocumentPages
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == pageId && p.ProjectId == projectId, cancellationToken)
            ?? throw new NotFoundException("DocumentPage", pageId);

        var version = request.VersionId.HasValue
            ? await dbContext.ReconstructionVersions
                .AsNoTracking()
                .FirstOrDefaultAsync(v => v.Id == request.VersionId.Value && v.Job.PageId == page.Id, cancellationToken)
            : await dbContext.ReconstructionVersions
                .AsNoTracking()
                .Where(v => v.Job.PageId == page.Id)
                .OrderByDescending(v => v.VersionNumber)
                .ThenByDescending(v => v.CreatedAt)
                .FirstOrDefaultAsync(cancellationToken);

        if (version is null)
        {
            throw new DomainValidationException("No rendered reconstruction version exists for this page yet.");
        }

        // Prefer seamless upright composite when available, otherwise enhanced or original composite
        string? imageKey = null;
        if (!string.IsNullOrWhiteSpace(version.MetadataJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(version.MetadataJson);
                if (doc.RootElement.TryGetProperty("renderReport", out var rr)
                    && rr.ValueKind == JsonValueKind.Object
                    && rr.TryGetProperty("seamlessOutputStorageKey", out var sk)
                    && sk.ValueKind == JsonValueKind.String)
                {
                    imageKey = sk.GetString();
                }
            }
            catch (JsonException)
            {
                // Ignore malformed metadata JSON and fall back to version columns.
            }
        }
        imageKey ??= !string.IsNullOrWhiteSpace(version.EnhancedOutputStorageKey)
            ? version.EnhancedOutputStorageKey
            : version.OriginalOutputStorageKey;

        if (string.IsNullOrWhiteSpace(imageKey))
        {
            throw new DomainValidationException("The selected reconstruction version does not have a rendered image yet.");
        }

        var intel = await dbContext.DocumentPageIntelligences
            .AsNoTracking()
            .FirstOrDefaultAsync(i => i.ProjectId == projectId && i.PageId == pageId, cancellationToken);

        var ocrText = intel?.FullPageText ?? string.Empty;
        if (string.IsNullOrWhiteSpace(ocrText))
        {
            var regions = await dbContext.DocumentTextRegions
                .AsNoTracking()
                .Where(r => r.ProjectId == projectId && r.PageId == pageId)
                .OrderBy(r => r.PageY)
                .ThenBy(r => r.PageX)
                .Select(r => r.DisplayText)
                .ToListAsync(cancellationToken);
            ocrText = string.Join('\n', regions.Where(t => !string.IsNullOrWhiteSpace(t)));
        }

        return await aiClient.RecoverTextAsync(
            new AiRecoverTextCommand(imageKey, ocrText, request.ModelOverride),
            cancellationToken);
    }
    */
}
