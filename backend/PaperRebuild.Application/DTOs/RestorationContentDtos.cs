namespace PaperRebuild.Application.DTOs;

public sealed record DocumentTypeSuggestionDto(
    string SuggestedType,
    double Confidence,
    bool IsAdvisoryOnly,
    bool HardDependency,
    IReadOnlyDictionary<string, double> ScoresByType,
    IReadOnlyList<string> Clues);

public sealed record ContinuityVectorDto(
    string Orientation,
    double AnchorX,
    double AnchorY,
    double AngleDeg,
    double LengthPx,
    bool NearBoundary);

public sealed record TableStructureAnalysisDto(
    bool HasTableStructure,
    int HorizontalLines,
    int VerticalLines,
    int EstimatedRows,
    int EstimatedCols,
    double GridRegularityScore,
    IReadOnlyList<ContinuityVectorDto> ContinuityVectors);

public sealed record DiagramContinuityAnalysisDto(
    bool HasDiagramStructure,
    double StrokeDensity,
    IReadOnlyList<double> DominantStrokeOrientationsDeg,
    int BorderExitStrokes,
    double ContinuityReadinessScore);

public sealed record DegradedRegionBoxDto(
    string RegionId,
    string? FragmentId,
    string? FragmentCode,
    string Kind,
    int X,
    int Y,
    int Width,
    int Height,
    double Severity,
    double Confidence,
    bool RequiresReview,
    string Summary);

public sealed record ContentIntelligenceDto(
    string AlgorithmVersion,
    Guid ProjectId,
    Guid PageId,
    DocumentTypeSuggestionDto DocumentTypeSuggestion,
    TableStructureAnalysisDto TableStructure,
    DiagramContinuityAnalysisDto DiagramContinuity,
    IReadOnlyList<DegradedRegionBoxDto> DegradedRegions,
    bool ReviewRecommended,
    IReadOnlyDictionary<string, int> OcrScriptSummary,
    double ProcessingMs);

public sealed record AnalyzePageContentRequest(bool ScanDegradedRegions = true);

public sealed record OcrScriptEvaluationRowDto(
    string ScriptId,
    string Label,
    string ModelSupportStatus,
    string EngineBackend,
    int SamplesTested,
    double DetectionRate,
    double CharAccuracy,
    double MeanConfidence,
    double LatencyMs,
    string Notes);

public sealed record OcrLanguageEvaluationReportDto(
    string AlgorithmVersion,
    string ActiveBackend,
    IReadOnlyList<OcrScriptEvaluationRowDto> EvaluatedScripts,
    IReadOnlyList<string> SummaryNotes,
    double ProcessingMs);

public sealed record RestorationSettingsDto(
    bool EnableRestoration = false,
    bool ExplicitUserConsent = false,
    bool RestoreMissingGaps = true,
    bool NormalizeStains = true,
    bool SmoothFoldCreases = true,
    bool RecoverFadedText = true,
    IReadOnlyList<string>? TargetRegionIds = null,
    string RestorationLabelText = "RESTORED DERIVATIVE - GENERATED REGIONS ANNOTATED");

public sealed record ApplyRestorationRequest(
    RestorationSettingsDto? Settings = null,
    string? IdempotencyKey = null);

public sealed record GeneratedRestorationRegionDto(
    string RegionId,
    string Kind,
    int X,
    int Y,
    int Width,
    int Height,
    int PixelCount,
    double Confidence,
    string AnnotationLabel);

public sealed record RestorationDerivativeReportDto(
    Guid? SourceVersionId,
    string AlgorithmVersion,
    string OutputLabel,
    string RestorationOutputStorageKey,
    string RestorationMaskStorageKey,
    string SourceOriginalSha256,
    string RestoredSha256,
    string MaskSha256,
    bool ExplicitConsentRecorded,
    bool PreservedOriginalUnmodified,
    IReadOnlyList<GeneratedRestorationRegionDto> GeneratedRegions,
    int GeneratedPixelCount,
    double GeneratedAreaRatio,
    RestorationSettingsDto Settings,
    double ProcessingMs);

public sealed record RestoredVersionResponse(
    Guid SourceVersionId,
    ReconstructionVersionDetailDto RestoredVersion,
    RestorationDerivativeReportDto Restoration);
