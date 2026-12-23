import type { EnhancementReportDto } from './enhancementExport';

export interface SolverConfigDto {
  minAnchorScore?: number;
  minEdgeScore?: number;
  maxPairOverlapRatio?: number;
  maxCycleTranslationErrorPx?: number;
  maxCycleRotationErrorDeg?: number;
  maxPlacementOverlapRatio?: number;
  refineIterations?: number;
  allowPartial?: boolean;
  maxAlternativeLayouts?: number;
  strategy?: 'auto' | 'greedy' | 'beam_dsu';
  beamWidth?: number;
  enableLocalRepair?: boolean;
  maxSolveTimeMs?: number;
}

export interface LockedPlacementAnchorRequest {
  fragmentId: string;
  x: number;
  y: number;
  rotation: number;
  scale?: number;
  isVerified?: boolean;
}

export interface RunGlobalSolveRequest {
  matchJobId?: string;
  useLockedAnchorsFromLatestVersion?: boolean;
  lockedAnchors?: LockedPlacementAnchorRequest[];
  config?: SolverConfigDto;
  idempotencyKey?: string;
}

export interface ApplyAlternativeLayoutRequest {
  layoutIndex: number;
  notes?: string;
}

export interface PlacedFragmentPoseDto {
  placementId?: string | null;
  fragmentId: string;
  fragmentCode: string;
  x: number;
  y: number;
  rotation: number;
  scale: number;
  confidence: number;
  isLocked: boolean;
  isVerified: boolean;
  placementSource: 'automatic' | 'manual' | string;
  componentId: string;
  needsReview: boolean;
  reviewReasons: string[];
}

export interface UnplacedFragmentDto {
  fragmentId: string;
  fragmentCode: string;
  reason: string;
  bestCandidateScore: number | null;
  candidateMatchIds: string[];
}

export interface ContradictionDto {
  kind: string;
  severity: 'warning' | 'error' | string;
  fragmentIds: string[];
  matchIds: string[];
  translationErrorPx: number | null;
  rotationErrorDeg: number | null;
  overlapRatio: number | null;
  resolutionAction: string;
  details: string;
}

export interface ConnectedComponentDto {
  componentId: string;
  fragmentIds: string[];
  edgeMatchIds: string[];
  meanConfidence: number;
  boundingBox: number[];
}

export interface CanvasBoundsDto {
  minX: number;
  minY: number;
  maxX: number;
  maxY: number;
  width: number;
  height: number;
  inferredFromPageSettings: boolean;
  targetPageWidth: number | null;
  targetPageHeight: number | null;
  exceedsPageBounds: boolean;
}

export interface AlternativeLayoutSummaryDto {
  layoutIndex: number;
  placedCount: number;
  unplacedCount: number;
  globalScore: number;
  contradictionCount: number;
  reason: string;
  placements: PlacedFragmentPoseDto[];
  unplacedFragments: UnplacedFragmentDto[];
  canvasBounds: CanvasBoundsDto;
}

export interface SolverDiagnosticsDto {
  nodesTotal: number;
  edgesTotal: number;
  acceptedEdgesUsed: number;
  rejectedEdgesIgnored: number;
  placedCount: number;
  unplacedCount: number;
  componentCount: number;
  cycleContradictions: number;
  overlapConflicts: number;
  lockedAnchorCount: number;
  globalConsistencyScore: number;
  meanSeamResidualPx: number;
  requiresManualReview: boolean;
  strategyUsed?: string | null;
  notes: string[];
}

export interface ReconstructionVersionSummaryDto {
  versionId: string;
  jobId: string;
  pageId: string;
  versionNumber: number;
  algorithmVersion: string;
  placedCount: number;
  unplacedCount: number;
  componentCount: number;
  contradictionCount: number;
  globalConsistencyScore: number;
  requiresManualReview: boolean;
  createdAt: string;
  hasOriginalOutput?: boolean;
  hasEnhancedOutput?: boolean;
  hasAiFillOutput?: boolean;
}

export interface RenderOriginalRequest {
  maxRenderDimensionPx?: number;
  interpolation?: 'nearest' | 'bilinear';
  overlapErrorRatioThreshold?: number;
  lowConfidenceThreshold?: number;
  idempotencyKey?: string;
  seamlessMode?: boolean;
  seamRefinePx?: number;
  equalizeExposure?: boolean;
  featherRadiusPx?: number;
  bridgeMicroGapsPx?: number;
}

export interface FragmentProvenanceRecordDto {
  fragmentId: string;
  fragmentCode: string;
  sourceUploadId: string;
  sourceUploadChecksum: string;
  imageStorageKey: string;
  maskStorageKey: string | null;
  placedX: number;
  placedY: number;
  rotation: number;
  scale: number;
  affineMatrix2x3: number[][];
  foregroundPixels: number;
  compositedPixels: number;
  overlappedPixels: number;
  outOfBoundsPixels: number;
  visibleBbox: number[];
}

export interface OverlapConflictItemDto {
  fragmentAId: string;
  fragmentBId: string;
  fragmentACode: string;
  fragmentBCode: string;
  overlapPixels: number;
  overlapRatio: number;
}

export interface ValidationCheckItemDto {
  checkName: string;
  passed: boolean;
  severity: 'info' | 'warning' | 'error' | string;
  count: number;
  details: string;
}

export interface RenderValidationReportDto {
  isValid: boolean;
  hasDuplicates: boolean;
  duplicateFragmentIds: string[];
  overlapPixelCount: number;
  overlapAreaRatio: number;
  overlapConflicts: OverlapConflictItemDto[];
  outOfBoundsFragmentIds: string[];
  outOfBoundsPixelCount: number;
  disconnectedComponentCount: number;
  unplacedFragmentCount: number;
  lowConfidenceFragmentIds: string[];
  visibleFragmentPixels: number;
  missingGapPixels: number;
  missingGapRatio: number;
  checks: ValidationCheckItemDto[];
}

export interface PixelProvenanceSummaryDto {
  totalVisiblePixels: number;
  traceablePixels: number;
  untraceablePixels: number;
  uniqueSourceUploads: string[];
  uniqueSourceChecksums: string[];
  interpolation: string;
}

export interface AssemblyStepFrameDto {
  stepIndex: number;
  stage: string;
  title: string;
  description: string;
  imageStorageKey: string;
  metrics: Record<string, number>;
}

export interface RenderOutputReportDto {
  sourceVersionId: string | null;
  rendererVersion: string;
  coordinateConvention: string;
  renderScale: number;
  canvasWidth: number;
  canvasHeight: number;
  originalOutputStorageKey: string;
  previewOutputStorageKey: string;
  outputSha256: string;
  previewSha256: string;
  validationReport: RenderValidationReportDto;
  fragmentProvenance: FragmentProvenanceRecordDto[];
  pixelProvenanceSummary: PixelProvenanceSummaryDto;
  processingMs: number;
  seamlessOutputStorageKey?: string | null;
  seamlessSha256?: string | null;
  assemblySteps?: AssemblyStepFrameDto[] | null;
}

export interface AutoReconstructProgressEvent {
  runId: string;
  pageId: string;
  stage: string;
  status: 'running' | 'completed' | 'failed' | string;
  progressPercent: number;
  message: string;
  timestamp: string;
  enhancedVersionId?: string | null;
  renderedVersionId?: string | null;
  fragmentsCount?: number | null;
  placedCount?: number | null;
  candidateMatchesCount?: number | null;
  assemblySteps?: AssemblyStepFrameDto[] | null;
}

export interface AutoReconstructRequest {
  seamlessBlend?: boolean;
  cleanOutput?: boolean;
  equalizeExposure?: boolean;
  forceReprocess?: boolean;
  idempotencyKey?: string;
}

export interface AutoReconstructStageSummaryDto {
  stage: string;
  status: string;
  details: string;
  durationMs: number;
}

export interface AutoReconstructResponse {
  projectId: string;
  pageId: string;
  finalVersion: ReconstructionVersionDetailDto;
  solvedVersionId: string;
  renderedVersionId: string;
  enhancedVersionId: string;
  uploadsProcessed: number;
  fragmentsCount: number;
  candidateMatchesCount: number;
  placedCount: number;
  unplacedCount: number;
  seamlessBlendApplied: boolean;
  cleanOutputApplied: boolean;
  stages: AutoReconstructStageSummaryDto[];
  totalDurationMs: number;
}

export interface ReconstructionVersionDetailDto {
  versionId: string;
  jobId: string;
  pageId: string;
  versionNumber: number;
  algorithmVersion: string;
  canvasBounds: CanvasBoundsDto;
  diagnostics: SolverDiagnosticsDto;
  placements: PlacedFragmentPoseDto[];
  unplacedFragments: UnplacedFragmentDto[];
  components: ConnectedComponentDto[];
  contradictions: ContradictionDto[];
  alternatives: AlternativeLayoutSummaryDto[];
  createdAt: string;
  render?: RenderOutputReportDto | null;
  enhancement?: EnhancementReportDto | null;
  restoration?: import('./restorationContent').RestorationDerivativeReportDto | null;
}

export interface RenderedVersionResponse {
  sourceVersionId: string;
  renderedVersion: ReconstructionVersionDetailDto;
  render: RenderOutputReportDto;
}

export interface EditablePlacementInput {
  fragmentId: string;
  x: number;
  y: number;
  rotation: number;
  scale?: number;
  isLocked: boolean;
  isVerified: boolean;
  placementSource?: string;
}

export interface SaveManualReconstructionRequest {
  placements: EditablePlacementInput[];
  expectedLatestVersionNumber?: number;
  notes?: string;
  isAutosave?: boolean;
  idempotencyKey?: string;
}

export interface RestoreVersionRequest {
  expectedLatestVersionNumber?: number;
  notes?: string;
}

export interface MarkPlacementReviewedRequest {
  isVerified: boolean;
  isLocked?: boolean;
  reviewNotes?: string;
  expectedLatestVersionNumber?: number;
}

export interface PlacementDiffItemDto {
  fragmentId: string;
  fragmentCode: string;
  changeType: string;
  oldX: number | null;
  oldY: number | null;
  oldRotation: number | null;
  oldLocked: boolean | null;
  newX: number | null;
  newY: number | null;
  newRotation: number | null;
  newLocked: boolean | null;
  placementSource: string | null;
}

export interface ReconstructionVersionDiffDto {
  versionAId: string;
  versionBId: string;
  versionANumber: number;
  versionBNumber: number;
  addedCount: number;
  removedCount: number;
  movedCount: number;
  lockChangedCount: number;
  diffs: PlacementDiffItemDto[];
}
