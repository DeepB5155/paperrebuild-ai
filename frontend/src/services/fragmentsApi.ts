import { apiRequest, getApiBaseUrl } from './apiClient';
import { getStoredSession } from './authStorage';
import type { PagedResult } from '../types/projects';
import type {
  ConfirmFragmentsResponse,
  DetectFragmentsRequest,
  DetectFragmentsResponse,
  EdgeType,
  ExtractPageFeaturesResponse,
  FragmentDetailDto,
  FragmentDetectionStatus,
  FragmentFeatureDetailDto,
} from '../types/fragments';

export function fetchPageFragments(
  pageId: string,
  params: {
    page?: number;
    pageSize?: number;
    uploadId?: string;
    edgeType?: EdgeType | '';
    detectionStatus?: FragmentDetectionStatus | '';
  } = {},
): Promise<PagedResult<FragmentDetailDto>> {
  const qs = new URLSearchParams();
  if (params.page) qs.set('page', String(params.page));
  if (params.pageSize) qs.set('pageSize', String(params.pageSize));
  if (params.uploadId) qs.set('uploadId', params.uploadId);
  if (params.edgeType) qs.set('edgeType', params.edgeType);
  if (params.detectionStatus) qs.set('detectionStatus', params.detectionStatus);
  const q = qs.toString();
  return apiRequest<PagedResult<FragmentDetailDto>>(`/api/v1/pages/${pageId}/fragments${q ? `?${q}` : ''}`);
}

export function detectPageFragments(
  pageId: string,
  payload: DetectFragmentsRequest = {},
): Promise<DetectFragmentsResponse> {
  return apiRequest<DetectFragmentsResponse>(`/api/v1/pages/${pageId}/detect`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(payload),
  });
}

export function updateFragment(
  fragmentId: string,
  payload: {
    edgeType?: EdgeType;
    detectionStatus?: FragmentDetectionStatus;
    rotationHint?: number;
    polygon?: number[][];
  },
): Promise<FragmentDetailDto> {
  return apiRequest<FragmentDetailDto>(`/api/v1/fragments/${fragmentId}`, {
    method: 'PATCH',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(payload),
  });
}

export function splitFragment(
  fragmentId: string,
  payload: { cutStart: number[]; cutEnd: number[]; minimumFragmentArea?: number },
): Promise<FragmentDetailDto[]> {
  return apiRequest<FragmentDetailDto[]>(`/api/v1/fragments/${fragmentId}/split`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(payload),
  });
}

export function mergePageFragments(pageId: string, fragmentIds: string[]): Promise<FragmentDetailDto> {
  return apiRequest<FragmentDetailDto>(`/api/v1/pages/${pageId}/fragments/merge`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ fragmentIds }),
  });
}

export function confirmPageFragments(pageId: string): Promise<ConfirmFragmentsResponse> {
  return apiRequest<ConfirmFragmentsResponse>(`/api/v1/pages/${pageId}/fragments/confirm`, {
    method: 'POST',
  });
}

export function deleteFragment(fragmentId: string): Promise<void> {
  return apiRequest<void>(`/api/v1/fragments/${fragmentId}`, { method: 'DELETE' });
}

export async function fetchAuthorizedImageBlobUrl(relativePath: string): Promise<string> {
  const session = getStoredSession();
  const response = await fetch(`${getApiBaseUrl()}${relativePath}`, {
    headers: session?.accessToken ? { Authorization: `Bearer ${session.accessToken}` } : undefined,
  });
  if (!response.ok) {
    throw new Error(`Image asset fetch failed (${response.status})`);
  }
  const blob = await response.blob();
  return URL.createObjectURL(blob);
}

export function extractFragmentFeatures(
  fragmentId: string,
  payload: { ocrEnabled?: boolean; script?: string; force?: boolean } = {},
): Promise<FragmentFeatureDetailDto> {
  return apiRequest<FragmentFeatureDetailDto>(`/api/v1/fragments/${fragmentId}/extract-features`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(payload),
  });
}

export function extractPageFeatures(
  pageId: string,
  payload: { ocrEnabled?: boolean; script?: string; force?: boolean } = {},
): Promise<ExtractPageFeaturesResponse> {
  return apiRequest<ExtractPageFeaturesResponse>(`/api/v1/pages/${pageId}/extract-features`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(payload),
  });
}

export function fetchFragmentFeatures(fragmentId: string): Promise<FragmentFeatureDetailDto> {
  return apiRequest<FragmentFeatureDetailDto>(`/api/v1/fragments/${fragmentId}/features`);
}
