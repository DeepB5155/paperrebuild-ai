export type ExportFormat = 'Png' | 'Jpg' | 'Pdf';
export type ExportOutputType = 'Original' | 'Enhanced' | 'AiFill';

export interface EnhancementSettingsDto {
  lightingNormalization: boolean;
  backgroundCleanup: boolean;
  denoiseStrength: number;
  contrastGain: number;
  colorNormalization: boolean;
  sharpenAmount: number;
  enableAiFill: boolean;
  restoreRuledLines?: boolean;
  restorePaperGrain?: boolean;
  aiFillLabelText?: string;
  cleanOutput?: boolean;
}

export interface GeneratedRegionBoxDto {
  x: number;
  y: number;
  width: number;
  height: number;
  pixelCount: number;
}

export interface EnhancementReportDto {
  sourceVersionId: string | null;
  enhancementVersion: string;
  outputLabel: string;
  enhancedOutputStorageKey: string;
  sourceOriginalSha256: string;
  enhancedSha256: string;
  aiFillEnabled: boolean;
  aiFillOutputLabel: string | null;
  aiFillOutputStorageKey: string | null;
  aiFillSha256: string | null;
  generatedRegions: GeneratedRegionBoxDto[];
  generatedPixelCount: number;
  generatedAreaRatio: number;
  ruledLinesRestoredCount?: number;
  settings: EnhancementSettingsDto;
  processingMs: number;
}

export interface ExportPageProvenanceDto {
  pageId: string;
  pageNumber: number;
  versionId: string;
  versionNumber: number;
  outputLabel: string;
  sourceImageSha256: string;
  renderedWidth: number;
  renderedHeight: number;
}

export interface CreateExportRequest {
  format: ExportFormat;
  outputType: ExportOutputType;
  pageVersionIds?: string[];
  pageSize?: string;
  dpi?: number;
  jpgQuality?: number;
  jpgBackgroundRgb?: number[];
  includeBoundaries?: boolean;
  includeConfidence?: boolean;
  includeGaps?: boolean;
  idempotencyKey?: string;
}

export interface ExportedFileDetailDto {
  id: string;
  projectId: string;
  versionId: string;
  jobId: string | null;
  format: ExportFormat;
  outputType: ExportOutputType;
  outputLabel: string;
  status: string;
  progressPercent: number;
  fileName: string;
  contentType: string;
  fileSizeBytes: number;
  sha256Hash: string | null;
  pageCount: number;
  pages: ExportPageProvenanceDto[];
  errorMessage: string | null;
  createdAt: string;
}
