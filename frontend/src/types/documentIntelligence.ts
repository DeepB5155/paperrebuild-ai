export interface PageOcrTextRegionDto {
  id: string;
  regionId: string;
  fragmentId: string;
  fragmentCode: string;
  pageId: string;
  pageNumber: number;
  ocrText: string;
  displayText: string;
  confidence: number;
  pageX: number;
  pageY: number;
  pageWidth: number;
  pageHeight: number;
  isUserCorrected: boolean;
  correctionNote: string | null;
  correctedAt: string | null;
  sourceLayer: string;
  originalPixelsPreserved: boolean;
}

export interface ExtractedTableCellDto {
  rowIndex: number;
  colIndex: number;
  text: string;
  confidence: number;
  pageX: number;
  pageY: number;
  pageWidth: number;
  pageHeight: number;
  sourceFragmentId: string;
  sourceFragmentCode: string;
}

export interface ExtractedTableRecordDto {
  tableId: string;
  pageId: string;
  pageNumber: number;
  rowCount: number;
  colCount: number;
  confidence: number;
  pageX: number;
  pageY: number;
  pageWidth: number;
  pageHeight: number;
  cells: ExtractedTableCellDto[];
  csvPreview: string;
  provenanceFragmentIds: string[];
}

export interface DocumentCategorizationSuggestionDto {
  category: string;
  confidence: number;
  isAdvisoryOnly: boolean;
  keywordsMatched: string[];
  explanation: string;
}

export interface PageDocumentIntelligenceDto {
  intelligenceId: string;
  algorithmVersion: string;
  projectId: string;
  pageId: string;
  pageNumber: number;
  versionId: string | null;
  textRegions: PageOcrTextRegionDto[];
  extractedTables: ExtractedTableRecordDto[];
  categorization: DocumentCategorizationSuggestionDto;
  fullPageText: string;
  originalPixelsNote: string;
  processingMs: number;
  updatedAt: string;
}

export interface ProjectSearchHitDto {
  hitId: string;
  projectId: string;
  pageId: string;
  pageNumber: number;
  regionRecordId: string;
  regionId: string;
  fragmentId: string;
  fragmentCode: string;
  snippet: string;
  matchedText: string;
  isUserCorrected: boolean;
  sourceLayer: string;
  pageX: number;
  pageY: number;
  pageWidth: number;
  pageHeight: number;
  score: number;
}

export interface ProjectSearchResponse {
  algorithmVersion: string;
  projectId: string;
  query: string;
  totalHits: number;
  hits: ProjectSearchHitDto[];
  processingMs: number;
}

export interface GroundedCitationDto {
  citationId: string;
  pageId: string;
  pageNumber: number;
  regionId: string;
  fragmentId: string;
  fragmentCode: string;
  quotedText: string;
  pageX: number;
  pageY: number;
  pageWidth: number;
  pageHeight: number;
  confidence: number;
  isUserCorrected: boolean;
}

export interface DocumentQaResponse {
  algorithmVersion: string;
  projectId: string;
  question: string;
  answer: string;
  summaryLines: string[];
  grounded: boolean;
  noUngroundedGeneration: boolean;
  ocrVsPixelDisclaimer: string;
  citations: GroundedCitationDto[];
  processingMs: number;
}

export interface SearchablePdfResponse {
  exportId: string;
  projectId: string;
  versionId: string;
  fileName: string;
  contentType: string;
  fileSizeBytes: number;
  sha256Hash: string | null;
  pageCount: number;
  indexedRegionCount: number;
  originalImageLayerPreserved: boolean;
  processingMs: number;
  createdAt: string;
}

// Ollama (Option 2) types disabled for now — uncomment to re-enable local offline text recovery:
/*
export interface LocalLlmStatusResponse {
  available: boolean;
  modelReady: boolean;
  baseUrl: string;
  configuredModel: string;
  installedModels: string[];
  setupHint: string;
}

export interface TextRecoveryChangeDto {
  originalSnippet: string;
  suggestedText: string;
  reason: string;
  confidence: string;
}

export interface LocalTextRecoveryResponse {
  available: boolean;
  modelUsed: string;
  originalOcrText: string;
  recoveredText: string;
  changes: TextRecoveryChangeDto[];
  disclaimer: string;
  originalPixelsModified: boolean;
  errorMessage: string | null;
  processingMs: number;
}
*/
