import { apiRequest } from './apiClient';
import type {
  DocumentQaResponse,
  // Ollama (Option 2) disabled for now:
  // LocalLlmStatusResponse,
  // LocalTextRecoveryResponse,
  PageDocumentIntelligenceDto,
  PageOcrTextRegionDto,
  ProjectSearchResponse,
  SearchablePdfResponse,
} from '../types/documentIntelligence';

export function extractPageIntelligence(
  projectId: string,
  pageId: string,
  forceFeatureExtraction = false,
): Promise<PageDocumentIntelligenceDto> {
  return apiRequest<PageDocumentIntelligenceDto>(
    `/api/v1/projects/${projectId}/pages/${pageId}/intelligence/extract`,
    {
      method: 'POST',
      body: JSON.stringify({ forceFeatureExtraction }),
    },
  );
}

export function fetchPageIntelligence(
  projectId: string,
  pageId: string,
): Promise<PageDocumentIntelligenceDto> {
  return apiRequest<PageDocumentIntelligenceDto>(
    `/api/v1/projects/${projectId}/intelligence/pages/${pageId}`,
  );
}

export function correctTextRegion(
  projectId: string,
  regionRecordId: string,
  correctedText: string,
  correctionNote?: string,
): Promise<PageOcrTextRegionDto> {
  return apiRequest<PageOcrTextRegionDto>(
    `/api/v1/projects/${projectId}/intelligence/regions/${regionRecordId}/correct`,
    {
      method: 'PATCH',
      body: JSON.stringify({ correctedText, correctionNote }),
    },
  );
}

export function searchProjectIntelligence(
  projectId: string,
  query: string,
  limit = 25,
): Promise<ProjectSearchResponse> {
  const params = new URLSearchParams({ q: query, limit: String(limit) });
  return apiRequest<ProjectSearchResponse>(
    `/api/v1/projects/${projectId}/intelligence/search?${params.toString()}`,
  );
}

export function askProjectQuestion(
  projectId: string,
  question: string,
): Promise<DocumentQaResponse> {
  return apiRequest<DocumentQaResponse>(
    `/api/v1/projects/${projectId}/intelligence/qa`,
    {
      method: 'POST',
      body: JSON.stringify({ question }),
    },
  );
}

export function generateSearchablePdf(
  projectId: string,
  dpi = 150,
): Promise<SearchablePdfResponse> {
  return apiRequest<SearchablePdfResponse>(
    `/api/v1/projects/${projectId}/intelligence/searchable-pdf`,
    {
      method: 'POST',
      body: JSON.stringify({ dpi }),
    },
  );
}

// Ollama (Option 2) API helpers disabled for now — uncomment to re-enable local offline text recovery:
/*
export function fetchLocalLlmStatus(model?: string): Promise<LocalLlmStatusResponse> {
  const qs = model ? `?model=${encodeURIComponent(model)}` : '';
  return apiRequest<LocalLlmStatusResponse>(`/api/v1/intelligence/local-llm/status${qs}`);
}

export function recoverPageText(
  projectId: string,
  pageId: string,
  versionId?: string,
  modelOverride?: string,
): Promise<LocalTextRecoveryResponse> {
  return apiRequest<LocalTextRecoveryResponse>(
    `/api/v1/projects/${projectId}/pages/${pageId}/intelligence/recover-text`,
    {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ versionId: versionId || undefined, modelOverride: modelOverride || undefined }),
    },
  );
}
*/
