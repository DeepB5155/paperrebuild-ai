import type { ReconstructionVersionDetailDto } from './reconstruction';

export interface DocumentTypeSuggestionDto {
  suggestedType: string;
  confidence: number;
  isAdvisoryOnly: boolean;
  hardDependency: boolean;
  scoresByType: Record<string, number>;
  clues: string[];
}

export interface ContinuityVectorDto {
  orientation: 'horizontal' | 'vertical' | 'diagonal';
  anchorX: number;
  anchorY: number;
  angleDeg: number;
  lengthPx: number;
  nearBoundary: boolean;
}

export interface TableStructureAnalysisDto {
  hasTableStructure: boolean;
  horizontalLines: number;
  verticalLines: number;
  estimatedRows: number;
  estimatedCols: number;
  gridRegularityScore: number;
  continuityVectors: ContinuityVectorDto[];
}

export interface DiagramContinuityAnalysisDto {
  hasDiagramStructure: boolean;
  strokeDensity: number;
  dominantStrokeOrientationsDeg: number[];
  borderExitStrokes: number;
  continuityReadinessScore: number;
}

export interface DegradedRegionBoxDto {
  regionId: string;
  fragmentId: string | null;
  fragmentCode: string | null;
  kind: 'fold_crease' | 'stain_discoloration' | 'faded_low_contrast' | 'torn_damaged_edge';
  x: number;
  y: number;
  width: number;
  height: number;
  severity: number;
  confidence: number;
  requiresReview: boolean;
  summary: string;
}

export interface ContentIntelligenceDto {
  algorithmVersion: string;
  projectId: string;
  pageId: string;
  documentTypeSuggestion: DocumentTypeSuggestionDto;
  tableStructure: TableStructureAnalysisDto;
  diagramContinuity: DiagramContinuityAnalysisDto;
  degradedRegions: DegradedRegionBoxDto[];
  reviewRecommended: boolean;
  ocrScriptSummary: Record<string, number>;
  processingMs: number;
}

export interface OcrScriptEvaluationRowDto {
  scriptId: string;
  label: string;
  modelSupportStatus:
    | 'supported_measured'
    | 'partial_latin_fallback'
    | 'unsupported_requires_specialized_model';
  engineBackend: string;
  samplesTested: number;
  detectionRate: number;
  charAccuracy: number;
  meanConfidence: number;
  latencyMs: number;
  notes: string;
}

export interface OcrLanguageEvaluationReportDto {
  algorithmVersion: string;
  activeBackend: string;
  evaluatedScripts: OcrScriptEvaluationRowDto[];
  summaryNotes: string[];
  processingMs: number;
}

export interface RestorationSettingsDto {
  enableRestoration: boolean;
  explicitUserConsent: boolean;
  restoreMissingGaps: boolean;
  normalizeStains: boolean;
  smoothFoldCreases: boolean;
  recoverFadedText: boolean;
  targetRegionIds?: string[] | null;
  restorationLabelText?: string;
}

export interface GeneratedRestorationRegionDto {
  regionId: string;
  kind: 'missing_gap_fill' | 'stain_normalization' | 'crease_smoothing' | 'contrast_recovery';
  x: number;
  y: number;
  width: number;
  height: number;
  pixelCount: number;
  confidence: number;
  annotationLabel: string;
}

export interface RestorationDerivativeReportDto {
  sourceVersionId: string | null;
  algorithmVersion: string;
  outputLabel: string;
  restorationOutputStorageKey: string;
  restorationMaskStorageKey: string;
  sourceOriginalSha256: string;
  restoredSha256: string;
  maskSha256: string;
  explicitConsentRecorded: boolean;
  preservedOriginalUnmodified: boolean;
  generatedRegions: GeneratedRestorationRegionDto[];
  generatedPixelCount: number;
  generatedAreaRatio: number;
  settings: RestorationSettingsDto;
  processingMs: number;
}

export interface RestoredVersionResponse {
  sourceVersionId: string;
  restoredVersion: ReconstructionVersionDetailDto;
  restoration: RestorationDerivativeReportDto;
}
