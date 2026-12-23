import type { DocumentPage } from './projects';

export interface MultiPageAssignmentClueDto {
  kind: string;
  weight: number;
  summary: string;
}

export interface FragmentPageAssignmentDto {
  fragmentId: string;
  fragmentCode: string;
  suggestedClusterId: string | null;
  suggestedPageIndex: number | null;
  suggestedPageId: string | null;
  status: 'assigned' | 'unassigned_uncertain' | string;
  confidence: number;
  runnerUpClusterId: string | null;
  runnerUpConfidence: number | null;
  clues: MultiPageAssignmentClueDto[];
  uncertaintyReason: string | null;
}

export interface DetectedHeaderFooterPatternDto {
  role: 'header' | 'footer' | 'template' | string;
  normalizedText: string;
  occurrenceCount: number;
  clusterIds: string[];
  fragmentIds: string[];
  layoutSignature: string;
}

export interface FrontBackLinkSuggestionDto {
  clusterAId: string;
  clusterBId: string;
  suggestedFrontClusterId: string;
  suggestedBackClusterId: string;
  confidence: number;
  evidence: string[];
}

export interface SuggestedPageClusterDto {
  clusterId: string;
  suggestedOrder: number;
  mappedPageId: string | null;
  pageNumberHint: number | null;
  extractedHeader: string | null;
  extractedFooter: string | null;
  templateSignature: string;
  fragmentIds: string[];
  meanConfidence: number;
  orderingConfidence: number;
  orderingClues: string[];
}

export interface MultiPageDiagnosticsDto {
  totalFragments: number;
  assignedCount: number;
  unassignedCount: number;
  clusterCount: number;
  frontBackPairsFound: number;
  repeatedPatternsFound: number;
  singlePagePreserved: boolean;
  notes: string[];
}

export interface MultiPageIntelligenceDto {
  algorithmVersion: string;
  projectId: string;
  pageMode: string;
  clusters: SuggestedPageClusterDto[];
  assignments: FragmentPageAssignmentDto[];
  unassignedFragments: FragmentPageAssignmentDto[];
  detectedPatterns: DetectedHeaderFooterPatternDto[];
  frontBackLinks: FrontBackLinkSuggestionDto[];
  diagnostics: MultiPageDiagnosticsDto;
  existingPages: DocumentPage[];
  processingMs: number;
}

export interface AnalyzeMultiPageRequest {
  minAssignmentConfidence?: number;
  minClusterSimilarity?: number;
  targetPageCount?: number | null;
  allowFrontBackDetection?: boolean;
}

export interface FragmentPageOverrideItem {
  fragmentId: string;
  targetPageId: string | null;
}

export interface ApplyMultiPageGroupingRequest {
  assignments: FragmentPageOverrideItem[];
  orderedPageIds?: string[];
  createMissingPages?: boolean;
}

export interface ApplyMultiPageGroupingResponse {
  projectId: string;
  reassignedCount: number;
  unassignedKeptCount: number;
  updatedPages: DocumentPage[];
}
