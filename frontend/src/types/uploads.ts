export type UploadType = 'Individual' | 'Combined';
export type QualityStatus = 'Good' | 'Warning' | 'Poor';

export interface UploadDto {
  id: string;
  projectId: string;
  pageId: string | null;
  originalFilename: string;
  contentType: string;
  fileSize: number;
  sha256Hash: string;
  uploadType: UploadType;
  width: number | null;
  height: number | null;
  exifOrientation: number | null;
  versionNumber: number;
  replacedByUploadId: string | null;
  hasWorkingCopy: boolean;
  createdAt: string;
  qualityStatus?: QualityStatus | null;
  qualityScore?: number | null;
  hasPreprocessingResult?: boolean;
  warningCount?: number;
}

export interface QualityWarningDto {
  code: string;
  severity: 'info' | 'warning' | 'critical' | string;
  metric: string;
  value: number;
  threshold: number;
  message: string;
  retakeSuggestion: string;
}

export interface QualityMetricsDto {
  originalWidth: number;
  originalHeight: number;
  workingWidth: number;
  workingHeight: number;
  channels: number;
  colorMode: string;
  exifOrientation: number;
  blurLaplacianVariance: number;
  sharpnessScore: number;
  meanBrightness: number;
  underexposedRatio: number;
  overexposedRatio: number;
  exposureScore: number;
  contrastRms: number;
  dynamicRangeP5P95: number;
  contrastScore: number;
  glareRatio: number;
  glareScore: number;
  shadowImbalance: number;
  shadowScore: number;
  backgroundUniformity: number;
  estimatedForegroundRatio: number;
  paperBackgroundContrast: number;
  perspectiveSkewDeg: number;
  perspectiveDistortionScore: number;
  perspectiveCorrected: boolean;
  qualityScore: number;
  qualityStatus: string;
}

export interface CoordinateTransformDto {
  originalWidth: number;
  originalHeight: number;
  exifOrientation: number;
  orientedWidth: number;
  orientedHeight: number;
  workingWidth: number;
  workingHeight: number;
  originalToWorkingMatrix: number[][];
  workingToOriginalMatrix: number[][];
  operations: string[];
}

export interface UploadQualityReportDto {
  uploadId: string;
  projectId: string;
  algorithmVersion: string;
  configHash: string;
  sourceSha256: string;
  workingSha256: string;
  qualityScore: number;
  qualityStatus: QualityStatus;
  hasThumbnail: boolean;
  hasPreview: boolean;
  metrics: QualityMetricsDto;
  warnings: QualityWarningDto[];
  retakeSuggestions: string[];
  coordinateTransform: CoordinateTransformDto;
  processingMs: number;
  updatedAt: string;
}

export interface BatchPreprocessResponse {
  processed: UploadQualityReportDto[];
  totalRequested: number;
  totalSucceeded: number;
  totalFailed: number;
}

export interface UploadFailureItem {
  filename: string;
  errorCode: string;
  message: string;
  existingUploadId: string | null;
}

export interface BatchUploadResponse {
  uploaded: UploadDto[];
  rejected: UploadFailureItem[];
  totalSubmitted: number;
  totalSucceeded: number;
  totalRejected: number;
}

export interface SignedUrlResponse {
  uploadId: string;
  url: string;
  expiresAtUtc: string;
}
