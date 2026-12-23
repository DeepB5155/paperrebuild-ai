export type EdgeType = 'Unknown' | 'Straight' | 'Irregular' | 'Mixed';
export type FragmentDetectionStatus = 'Detected' | 'Reviewed' | 'Corrected' | 'Rejected';

export interface FragmentTransformDto {
  sourceToFragmentMatrix: number[][];
  fragmentToSourceMatrix: number[][];
}

export interface FragmentLineageDto {
  operation: string;
  sourceFragmentIds: string[];
  note: string | null;
}

export interface FragmentDetailDto {
  id: string;
  pageId: string;
  uploadId: string;
  fragmentCode: string;
  edgeType: EdgeType;
  detectionStatus: FragmentDetectionStatus;
  sourceX: number;
  sourceY: number;
  sourceWidth: number;
  sourceHeight: number;
  width: number;
  height: number;
  areaPx: number;
  perimeterPx: number;
  rotationHint: number | null;
  qualityScore: number | null;
  isTouchingSplit: boolean;
  isOverlappingSuspect: boolean;
  hasMask: boolean;
  algorithmVersion: string | null;
  sourcePolygon: number[][];
  localPolygon: number[][];
  transform: FragmentTransformDto;
  lineage: FragmentLineageDto | null;
  createdAt: string;
  updatedAt: string;
  hasFeatures?: boolean;
  ocrPreview?: string | null;
  ocrConfidence?: number | null;
  featureQualityScore?: number | null;
}

export interface GeometryFeaturesDto {
  areaPx: number;
  perimeterPx: number;
  width: number;
  height: number;
  aspectRatio: number;
  centroid: number[];
  boundingBox: number[];
  convexHullArea: number;
  solidity: number;
  principalOrientationDeg: number;
  cornerCount: number;
  corners: number[][];
  contourPointsCount: number;
  curvatureMean: number;
  curvatureStd: number;
  approxStraightSegmentsCount: number;
}

export interface BoundaryEdgeSegmentDto {
  segmentIndex: number;
  startPoint: number[];
  endPoint: number[];
  lengthPx: number;
  tangentDeg: number;
  curvatureMean: number;
  curvatureStd: number;
  roughness: number;
  edgeClass: string;
  edgeConfidence: number;
  shapeSignature: number[];
  nearEdgeMeanRgb: number[];
  nearEdgeGradientEnergy: number;
}

export interface EdgeFeaturesDto {
  overallEdgeClass: string;
  straightEdgeRatio: number;
  irregularEdgeRatio: number;
  dominantSidesCount: number;
  segments: BoundaryEdgeSegmentDto[];
}

export interface LineAnchorDto {
  orientation: string;
  x1: number;
  y1: number;
  x2: number;
  y2: number;
  lengthPx: number;
}

export interface VisualFeaturesDto {
  rgbHistogram24: number[];
  labMean: number[];
  labStd: number[];
  dominantColorsRgb: number[][];
  gradientOrientationHist8: number[];
  textureHistogram8: number[];
  textureContrast: number;
  textureEntropy: number;
  keypointCount: number;
  keypointSpatialQuadrants: number[];
  tableLineCount: number;
  horizontalLineCount: number;
  verticalLineCount: number;
  diagramStrokeDensity: number;
  inkCoverageRatio: number;
  photographicRegionRatio: number;
  lineContinuityAnchors: LineAnchorDto[];
  contentTypeHints: string[];
}

export interface OcrTextBoxDto {
  text: string;
  confidence: number;
  boxPolygon: number[][];
  center: number[];
  angleDeg: number;
  orientationBucket: number;
}

export interface OcrResultDto {
  ocrAvailable: boolean;
  engineBackend: string;
  script: string;
  recognizedText: string;
  meanConfidence: number;
  boxCount: number;
  dominantOrientationDeg: number;
  boxes: OcrTextBoxDto[];
  status: string;
  limitations: string;
  failureReason: string | null;
}

export interface FeatureQualityIndicatorsDto {
  featureQualityScore: number;
  missingSignals: string[];
  maskCoverageRatio: number;
  backgroundLeakPrevented: boolean;
  isLowResolutionForOcr: boolean;
}

export interface FragmentFeatureDetailDto {
  id: string;
  fragmentId: string;
  fragmentCode: string;
  featureVersion: string;
  featureHash: string;
  hasDebugOverlay: boolean;
  ocrText: string | null;
  geometry: GeometryFeaturesDto;
  edges: EdgeFeaturesDto;
  visual: VisualFeaturesDto;
  ocr: OcrResultDto;
  qualityIndicators: FeatureQualityIndicatorsDto;
  processingMs: number;
  createdAt: string;
  updatedAt: string;
}

export interface ExtractPageFeaturesResponse {
  pageId: string;
  features: FragmentFeatureDetailDto[];
  totalFragments: number;
  totalExtracted: number;
}

export interface DetectFragmentsRequest {
  uploadId?: string | null;
  segmentationMode?: 'automatic' | 'individual' | 'combined';
  removeBackground?: boolean;
  detectOverlappingPieces?: boolean;
  minimumFragmentArea?: number;
  replaceExisting?: boolean;
}

export interface DetectFragmentsResponse {
  pageId: string;
  fragments: FragmentDetailDto[];
  totalDetected: number;
  totalUploadsProcessed: number;
}

export interface ConfirmFragmentsResponse {
  pageId: string;
  confirmedCount: number;
  pageStatus: string;
}
