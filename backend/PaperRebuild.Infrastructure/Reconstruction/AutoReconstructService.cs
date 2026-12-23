using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Exceptions;
using PaperRebuild.Infrastructure.Persistence;

namespace PaperRebuild.Infrastructure.Reconstruction;

public sealed class AutoReconstructService(
    PaperRebuildDbContext dbContext,
    IResourceOwnershipService ownershipService,
    IPreprocessingService preprocessingService,
    IFragmentService fragmentService,
    IFeatureExtractionService featureExtractionService,
    IMatchingService matchingService,
    IReconstructionSolverService solverService,
    IOriginalRenderService renderService,
    IEnhancementService enhancementService,
    IAutoReconstructProgressHub progressHub,
    TimeProvider timeProvider,
    ILogger<AutoReconstructService> logger) : IAutoReconstructService
{
    public async Task<AutoReconstructResponse> RunAsync(
        Guid userId,
        Guid pageId,
        AutoReconstructRequest request,
        CancellationToken cancellationToken)
    {
        await ownershipService.EnsurePageOwnerAsync(pageId, userId, cancellationToken);

        var runId = Guid.NewGuid();
        var currentStage = "preprocess";
        void Emit(
            string stage,
            string status,
            int progressPercent,
            string message,
            Guid? enhancedVersionId = null,
            Guid? renderedVersionId = null,
            int? fragmentsCount = null,
            int? placedCount = null,
            int? candidateMatchesCount = null,
            IReadOnlyList<AssemblyStepFrameDto>? assemblySteps = null)
        {
            currentStage = stage;
            progressHub.Publish(new AutoReconstructProgressEvent(
                runId,
                pageId,
                stage,
                status,
                progressPercent,
                message,
                timeProvider.GetUtcNow(),
                enhancedVersionId,
                renderedVersionId,
                fragmentsCount,
                placedCount,
                candidateMatchesCount,
                assemblySteps));
        }

        var totalSw = Stopwatch.StartNew();
        var page = await dbContext.DocumentPages
            .AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == pageId, cancellationToken)
            ?? throw new NotFoundException("DocumentPage", pageId);

        var uploads = await dbContext.Uploads
            .AsNoTracking()
            .Include(u => u.PreprocessingResult)
            .Where(u => u.ProjectId == page.ProjectId && u.PageId == pageId && !u.IsDeleted && u.ReplacedByUploadId == null)
            .OrderBy(u => u.CreatedAt)
            .ToListAsync(cancellationToken);

        if (uploads.Count == 0)
        {
            throw new DomainValidationException(
                "Upload at least one combined sheet or individual piece photo to this page before running Auto-Reconstruct.");
        }

        var stages = new List<AutoReconstructStageSummaryDto>();
        try
        {

        // Stage 1: Preprocess pending uploads cleanly
        Emit("preprocess", "running", 5, $"Checking {uploads.Count} uploaded image(s) for illumination and deskew...");
        var sw = Stopwatch.StartNew();
        var preprocessedCount = 0;
        foreach (var upload in uploads)
        {
            if (request.ForceReprocess || upload.PreprocessingResult is null)
            {
                await preprocessingService.AnalyzeUploadAsync(
                    userId, upload.Id, new PreprocessUploadRequest(Force: request.ForceReprocess), cancellationToken);
                preprocessedCount++;
            }
        }
        var preprocessMsg = preprocessedCount > 0 ? $"Preprocessed {preprocessedCount} upload(s)." : "Using existing preprocessed images.";
        stages.Add(new AutoReconstructStageSummaryDto(
            "preprocess",
            "completed",
            preprocessMsg,
            Math.Round(sw.Elapsed.TotalMilliseconds, 1)));
        Emit("preprocess", "completed", 15, preprocessMsg);

        // Stage 2: Detect fragments for uploads without active fragments, or recover when a single photo
        // was previously segmented into only 1 fragment (e.g. uploaded as Individual instead of Combined).
        Emit("segment", "running", 20, "Detecting and separating individual paper pieces...");
        sw.Restart();
        var activePageFragments = await dbContext.Fragments
            .AsNoTracking()
            .Where(f => f.PageId == pageId && !f.IsDeleted)
            .Select(f => f.UploadId)
            .ToListAsync(cancellationToken);

        var coveredUploads = activePageFragments.ToHashSet();
        var singleUploadNeedsCombinedRecovery = !request.ForceReprocess && uploads.Count == 1 && activePageFragments.Count < 2;
        var segmentedUploads = 0;
        foreach (var upload in uploads)
        {
            var shouldDetect = request.ForceReprocess || !coveredUploads.Contains(upload.Id) || singleUploadNeedsCombinedRecovery;
            if (shouldDetect)
            {
                var mode = singleUploadNeedsCombinedRecovery ? "combined" : "automatic";
                await fragmentService.DetectForPageAsync(
                    userId,
                    pageId,
                    new DetectFragmentsRequest(
                        UploadId: upload.Id,
                        SegmentationMode: mode,
                        RemoveBackground: true,
                        DetectOverlappingPieces: true,
                        MinimumFragmentArea: 120,
                        ReplaceExisting: request.ForceReprocess || singleUploadNeedsCombinedRecovery),
                    cancellationToken);
                segmentedUploads++;
            }
        }

        var confirmed = await fragmentService.ConfirmPageFragmentsAsync(userId, pageId, cancellationToken);
        var segmentMsg = $"{confirmed.ConfirmedCount} fragment(s) ready ({segmentedUploads} upload(s) segmented).";
        stages.Add(new AutoReconstructStageSummaryDto(
            "segment",
            "completed",
            segmentMsg,
            Math.Round(sw.Elapsed.TotalMilliseconds, 1)));
        Emit("segment", "completed", 35, segmentMsg, fragmentsCount: confirmed.ConfirmedCount);

        // Stage 3: Extract geometric, visual & OCR features (refresh small batches automatically so OCR orientation stays current)
        Emit("features_ocr", "running", 40, $"Extracting edge contours, colors, ruled lines, and handwriting OCR for {confirmed.ConfirmedCount} piece(s)...", fragmentsCount: confirmed.ConfirmedCount);
        sw.Restart();
        var featureSummary = await featureExtractionService.ExtractForPageAsync(
            userId,
            pageId,
            new ExtractFeaturesRequest(OcrEnabled: true, Script: "latin", Force: request.ForceReprocess || confirmed.ConfirmedCount <= 25),
            cancellationToken);
        var featuresMsg = $"Extracted features/OCR for {featureSummary.TotalExtracted}/{featureSummary.TotalFragments} fragment(s).";
        stages.Add(new AutoReconstructStageSummaryDto(
            "features_ocr",
            "completed",
            featuresMsg,
            Math.Round(sw.Elapsed.TotalMilliseconds, 1)));
        Emit("features_ocr", "completed", 55, featuresMsg, fragmentsCount: confirmed.ConfirmedCount);

        // Stage 4: Pairwise matching
        Emit("matching", "running", 60, "Scoring pairwise torn edges, ruled lines, ink continuity, and text flow...", fragmentsCount: confirmed.ConfirmedCount);
        sw.Restart();
        var matchResult = await matchingService.RunForPageAsync(
            userId,
            pageId,
            new RunMatchingRequest(TopKPerFragment: 6, MaxCandidatesTotal: 500),
            cancellationToken);
        var matchMsg = $"Found {matchResult.Candidates.Count} candidate seam match(es).";
        stages.Add(new AutoReconstructStageSummaryDto(
            "matching",
            "completed",
            matchMsg,
            Math.Round(sw.Elapsed.TotalMilliseconds, 1)));
        Emit("matching", "completed", 72, matchMsg, fragmentsCount: confirmed.ConfirmedCount, candidateMatchesCount: matchResult.Candidates.Count);

        // Stage 5: Global layout solver (+ select higher coverage alternative if found)
        Emit("solve", "running", 75, "Solving global page layout and resolving overlapping candidates...", fragmentsCount: confirmed.ConfirmedCount, candidateMatchesCount: matchResult.Candidates.Count);
        sw.Restart();
        var solved = await solverService.SolvePageAsync(
            userId,
            pageId,
            new RunGlobalSolveRequest(
                MatchJobId: matchResult.Job.Id,
                UseLockedAnchorsFromLatestVersion: !request.ForceReprocess,
                Config: new SolverConfigDto(
                    MaxPlacementOverlapRatio: 0.025,
                    DeferAmbiguousOuterBridges: request.SeamlessBlend)),
            cancellationToken);

        var bestAlt = solved.Alternatives
            .OrderByDescending(a => a.PlacedCount)
            .ThenByDescending(a =>
                0.55 * a.GlobalScore +
                0.45 * a.SemanticCompactnessScore +
                0.25 * (a.Placements.Count > 0 ? a.Placements.Min(p => p.Confidence) : 0.0))
            .ThenBy(a => a.ContradictionCount)
            .FirstOrDefault();

        var primaryCompositeScore = solved.Alternatives.FirstOrDefault(a => a.LayoutIndex == 0) is { } p0
            ? 0.55 * p0.GlobalScore + 0.45 * p0.SemanticCompactnessScore + 0.25 * (p0.Placements.Count > 0 ? p0.Placements.Min(p => p.Confidence) : 0.0)
            : 0.0;
        var bestAltScore = bestAlt is not null
            ? 0.55 * bestAlt.GlobalScore + 0.45 * bestAlt.SemanticCompactnessScore + 0.25 * (bestAlt.Placements.Count > 0 ? bestAlt.Placements.Min(p => p.Confidence) : 0.0)
            : 0.0;

        if (bestAlt is not null && bestAlt.LayoutIndex != 0 &&
            (bestAlt.PlacedCount > solved.Diagnostics.PlacedCount ||
             (bestAlt.PlacedCount == solved.Diagnostics.PlacedCount && bestAltScore > primaryCompositeScore + 0.025)))
        {
            solved = await solverService.ApplyAlternativeLayoutAsync(
                userId,
                solved.VersionId,
                new ApplyAlternativeLayoutRequest(bestAlt.LayoutIndex, "Auto-Reconstruct selected highest-coverage coherent layout."),
                cancellationToken);
        }
        var solveMsg = $"Placed {solved.Diagnostics.PlacedCount}/{solved.Diagnostics.NodesTotal} fragment(s).";
        stages.Add(new AutoReconstructStageSummaryDto(
            "solve",
            "completed",
            solveMsg,
            Math.Round(sw.Elapsed.TotalMilliseconds, 1)));
        Emit(
            "solve",
            "completed",
            82,
            solveMsg,
            fragmentsCount: confirmed.ConfirmedCount,
            placedCount: solved.Diagnostics.PlacedCount,
            candidateMatchesCount: matchResult.Candidates.Count);

        // Stage 6: Render immutable original + tight cropped upright seamless composite, then produce clean enhanced final output
        Emit(
            "render_and_blend",
            "running",
            85,
            "Stitching pieces seamlessly, capturing assembly replay frames, and equalizing lighting...",
            fragmentsCount: confirmed.ConfirmedCount,
            placedCount: solved.Diagnostics.PlacedCount,
            candidateMatchesCount: matchResult.Candidates.Count);
        sw.Restart();
        var rendered = await renderService.RenderVersionAsync(
            userId,
            solved.VersionId,
            new RenderOriginalRequest(
                Interpolation: request.SeamlessBlend ? "bilinear" : "nearest",
                SeamlessMode: request.SeamlessBlend,
                SeamRefinePx: 12,
                EqualizeExposure: request.EqualizeExposure,
                FeatherRadiusPx: 2.5,
                BridgeMicroGapsPx: 6,
                CropToContent: request.SeamlessBlend,
                AutoUpright: request.SeamlessBlend,
                StitchComponents: request.SeamlessBlend),
            cancellationToken);

        var enhanced = await enhancementService.EnhanceVersionAsync(
            userId,
            rendered.RenderedVersion.VersionId,
            new EnhanceVersionRequest(
                Settings: new EnhancementSettingsDto(
                    LightingNormalization: true,
                    BackgroundCleanup: true,
                    DenoiseStrength: 0.20,
                    ContrastGain: 1.08,
                    ColorNormalization: true,
                    SharpenAmount: 0.22,
                    EnableAiFill: false,
                    CleanOutput: request.CleanOutput),
                UseSeamlessComposite: request.SeamlessBlend),
            cancellationToken);

        var renderMsg = request.SeamlessBlend ? "Rendered seamless tone-equalized page image." : "Rendered original composite image.";
        stages.Add(new AutoReconstructStageSummaryDto(
            "render_and_blend",
            "completed",
            renderMsg,
            Math.Round(sw.Elapsed.TotalMilliseconds, 1)));
        Emit(
            "render_and_blend",
            "completed",
            98,
            renderMsg,
            renderedVersionId: rendered.RenderedVersion.VersionId,
            fragmentsCount: confirmed.ConfirmedCount,
            placedCount: solved.Diagnostics.PlacedCount,
            candidateMatchesCount: matchResult.Candidates.Count,
            assemblySteps: rendered.Render.AssemblySteps);

        totalSw.Stop();
        logger.LogInformation(
            "Auto-Reconstruct finished page={PageId} finalVersion={VersionId} placed={Placed}/{Total} seamless={Seamless} ms={Ms}",
            pageId,
            enhanced.EnhancedVersion.VersionId,
            solved.Diagnostics.PlacedCount,
            solved.Diagnostics.NodesTotal,
            request.SeamlessBlend,
            Math.Round(totalSw.Elapsed.TotalMilliseconds, 1));

        Emit(
            "completed",
            "completed",
            100,
            $"Assembly finished: {solved.Diagnostics.PlacedCount}/{solved.Diagnostics.NodesTotal} piece(s) placed.",
            enhancedVersionId: enhanced.EnhancedVersion.VersionId,
            renderedVersionId: rendered.RenderedVersion.VersionId,
            fragmentsCount: confirmed.ConfirmedCount,
            placedCount: solved.Diagnostics.PlacedCount,
            candidateMatchesCount: matchResult.Candidates.Count,
            assemblySteps: rendered.Render.AssemblySteps);

        return new AutoReconstructResponse(
            page.ProjectId,
            pageId,
            enhanced.EnhancedVersion,
            solved.VersionId,
            rendered.RenderedVersion.VersionId,
            enhanced.EnhancedVersion.VersionId,
            uploads.Count,
            confirmed.ConfirmedCount,
            matchResult.Candidates.Count,
            solved.Diagnostics.PlacedCount,
            solved.Diagnostics.UnplacedCount,
            request.SeamlessBlend,
            request.CleanOutput,
            stages,
            Math.Round(totalSw.Elapsed.TotalMilliseconds, 1));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Emit(currentStage, "failed", 0, ex.Message);
            throw;
        }
    }
}
