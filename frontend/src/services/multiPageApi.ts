import { apiRequest } from './apiClient';
import type {
  AnalyzeMultiPageRequest,
  ApplyMultiPageGroupingRequest,
  ApplyMultiPageGroupingResponse,
  MultiPageIntelligenceDto,
} from '../types/multiPage';

export function analyzeMultiPageProject(
  projectId: string,
  request?: AnalyzeMultiPageRequest,
): Promise<MultiPageIntelligenceDto> {
  return apiRequest<MultiPageIntelligenceDto>(`/api/v1/projects/${projectId}/multipage/analyze`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(request ?? {}),
  });
}

export function applyMultiPageGrouping(
  projectId: string,
  request: ApplyMultiPageGroupingRequest,
): Promise<ApplyMultiPageGroupingResponse> {
  return apiRequest<ApplyMultiPageGroupingResponse>(`/api/v1/projects/${projectId}/multipage/apply`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(request),
  });
}
