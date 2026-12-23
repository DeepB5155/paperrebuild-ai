import { apiRequest } from './apiClient';
import type { PagedResult } from '../types/projects';
import type {
  CandidateMatchDto,
  CandidateMatchStatus,
  RunMatchingRequest,
  RunMatchingResponse,
} from '../types/matching';

export function runPageMatching(
  pageId: string,
  payload: RunMatchingRequest = {},
): Promise<RunMatchingResponse> {
  return apiRequest<RunMatchingResponse>(`/api/v1/pages/${pageId}/match`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(payload),
  });
}

export function fetchPageMatches(
  pageId: string,
  params: {
    page?: number;
    pageSize?: number;
    status?: CandidateMatchStatus | '';
    minScore?: number;
  } = {},
): Promise<PagedResult<CandidateMatchDto>> {
  const qs = new URLSearchParams();
  if (params.page) qs.set('page', String(params.page));
  if (params.pageSize) qs.set('pageSize', String(params.pageSize));
  if (params.status) qs.set('status', params.status);
  if (typeof params.minScore === 'number') qs.set('minScore', String(params.minScore));
  const query = qs.toString();
  return apiRequest<PagedResult<CandidateMatchDto>>(`/api/v1/pages/${pageId}/matches${query ? `?${query}` : ''}`);
}

export function updateCandidateMatchStatus(
  matchId: string,
  status: CandidateMatchStatus,
): Promise<CandidateMatchDto> {
  return apiRequest<CandidateMatchDto>(`/api/v1/matches/${matchId}`, {
    method: 'PATCH',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ status }),
  });
}
