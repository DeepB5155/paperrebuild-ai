import { API_BASE_URL, apiRequest } from './apiClient';
import { getStoredSession } from './authStorage';
import { fetchAuthorizedImageBlobUrl } from './fragmentsApi';
import type {
  ApplyAlternativeLayoutRequest,
  AssemblyStepFrameDto,
  AutoReconstructProgressEvent,
  AutoReconstructRequest,
  AutoReconstructResponse,
  MarkPlacementReviewedRequest,
  ReconstructionVersionDetailDto,
  ReconstructionVersionDiffDto,
  ReconstructionVersionSummaryDto,
  RenderedVersionResponse,
  RenderOriginalRequest,
  RestoreVersionRequest,
  RunGlobalSolveRequest,
  SaveManualReconstructionRequest,
} from '../types/reconstruction';

export function solvePageReconstruction(
  pageId: string,
  payload: RunGlobalSolveRequest = {},
): Promise<ReconstructionVersionDetailDto> {
  return apiRequest<ReconstructionVersionDetailDto>(`/api/v1/pages/${pageId}/reconstruct`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(payload),
  });
}

export function autoReconstructPage(
  pageId: string,
  payload: AutoReconstructRequest = {},
): Promise<AutoReconstructResponse> {
  return apiRequest<AutoReconstructResponse>(`/api/v1/pages/${pageId}/auto-reconstruct`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(payload),
  });
}

export function fetchPageReconstructions(pageId: string): Promise<ReconstructionVersionSummaryDto[]> {
  return apiRequest<ReconstructionVersionSummaryDto[]>(`/api/v1/pages/${pageId}/reconstructions`);
}

export function fetchReconstructionVersion(versionId: string): Promise<ReconstructionVersionDetailDto> {
  return apiRequest<ReconstructionVersionDetailDto>(`/api/v1/reconstructions/${versionId}`);
}

export function applyAlternativeLayout(
  versionId: string,
  payload: ApplyAlternativeLayoutRequest,
): Promise<ReconstructionVersionDetailDto> {
  return apiRequest<ReconstructionVersionDetailDto>(`/api/v1/reconstructions/${versionId}/apply-alternative`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(payload),
  });
}

export function renderOriginalComposite(
  versionId: string,
  payload: RenderOriginalRequest = {},
): Promise<RenderedVersionResponse> {
  return apiRequest<RenderedVersionResponse>(`/api/v1/reconstructions/${versionId}/render-original`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(payload),
  });
}

export function saveManualReconstructionVersion(
  baseVersionId: string,
  payload: SaveManualReconstructionRequest,
): Promise<ReconstructionVersionDetailDto> {
  return apiRequest<ReconstructionVersionDetailDto>(`/api/v1/reconstructions/${baseVersionId}/manual-save`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(payload),
  });
}

export function restoreReconstructionVersion(
  sourceVersionId: string,
  payload: RestoreVersionRequest = {},
): Promise<ReconstructionVersionDetailDto> {
  return apiRequest<ReconstructionVersionDetailDto>(`/api/v1/reconstructions/${sourceVersionId}/restore`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(payload),
  });
}

export function compareReconstructionVersions(
  versionAId: string,
  versionBId: string,
): Promise<ReconstructionVersionDiffDto> {
  return apiRequest<ReconstructionVersionDiffDto>(`/api/v1/reconstructions/${versionAId}/compare/${versionBId}`);
}

export function reviewReconstructionPlacement(
  versionId: string,
  fragmentId: string,
  payload: MarkPlacementReviewedRequest,
): Promise<ReconstructionVersionDetailDto> {
  return apiRequest<ReconstructionVersionDetailDto>(
    `/api/v1/reconstructions/${versionId}/fragments/${fragmentId}/review`,
    {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload),
    },
  );
}

export function fetchAssemblySteps(versionId: string): Promise<AssemblyStepFrameDto[]> {
  return apiRequest<AssemblyStepFrameDto[]>(`/api/v1/reconstructions/${versionId}/assembly-steps`);
}

export function fetchAssemblyStepImageUrl(versionId: string, stepIndex: number): Promise<string> {
  return fetchAuthorizedImageBlobUrl(`/api/v1/reconstructions/${versionId}/assembly-steps/${stepIndex}/image`);
}

export async function subscribeAutoReconstructStream(
  pageId: string,
  onEvent: (event: AutoReconstructProgressEvent) => void,
  signal: AbortSignal,
): Promise<void> {
  const session = getStoredSession();
  const headers: Record<string, string> = {
    Accept: 'text/event-stream',
  };
  if (session?.accessToken) {
    headers.Authorization = `Bearer ${session.accessToken}`;
  }

  const response = await fetch(`${API_BASE_URL}/api/v1/pages/${pageId}/auto-reconstruct/stream`, {
    method: 'GET',
    headers,
    signal,
  });

  if (!response.ok || !response.body) {
    return;
  }

  const reader = response.body.getReader();
  const decoder = new TextDecoder();
  let buffer = '';

  try {
    while (!signal.aborted) {
      const { value, done } = await reader.read();
      if (done) {
        break;
      }

      buffer += decoder.decode(value, { stream: true });
      const chunks = buffer.split('\n\n');
      buffer = chunks.pop() ?? '';

      for (const chunk of chunks) {
        const dataLines = chunk
          .split('\n')
          .map((line) => line.trim())
          .filter((line) => line.startsWith('data:'));

        if (dataLines.length === 0) {
          continue;
        }

        const jsonStr = dataLines.map((line) => line.slice(5).trim()).join('\n');
        try {
          const parsed = JSON.parse(jsonStr) as AutoReconstructProgressEvent;
          onEvent(parsed);
        } catch {
          // Ignore malformed keepalive chunks.
        }
      }
    }
  } finally {
    reader.releaseLock();
  }
}
