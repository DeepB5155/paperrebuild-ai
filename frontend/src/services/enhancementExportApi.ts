import { apiRequest, getApiBaseUrl } from './apiClient';
import { getStoredSession } from './authStorage';
import type {
  CreateExportRequest,
  EnhancementSettingsDto,
  ExportedFileDetailDto,
} from '../types/enhancementExport';
import type { EnhancementReportDto } from '../types/enhancementExport';
import type { ReconstructionVersionDetailDto } from '../types/reconstruction';

export interface EnhancedVersionResponse {
  sourceVersionId: string;
  enhancedVersion: ReconstructionVersionDetailDto;
  enhancement: EnhancementReportDto;
}

export function enhanceReconstructionVersion(
  versionId: string,
  settings?: Partial<EnhancementSettingsDto>,
  useSeamlessComposite?: boolean,
): Promise<EnhancedVersionResponse> {
  return apiRequest<EnhancedVersionResponse>(`/api/v1/reconstructions/${versionId}/enhance`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(
      useSeamlessComposite === undefined
        ? { settings: settings ?? {} }
        : { settings: settings ?? {}, useSeamlessComposite },
    ),
  });
}

export function createProjectExport(
  projectId: string,
  payload: CreateExportRequest,
): Promise<ExportedFileDetailDto> {
  return apiRequest<ExportedFileDetailDto>(`/api/v1/projects/${projectId}/exports`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(payload),
  });
}

export function fetchProjectExports(projectId: string): Promise<ExportedFileDetailDto[]> {
  return apiRequest<ExportedFileDetailDto[]>(`/api/v1/projects/${projectId}/exports`);
}

export function retryProjectExport(exportId: string): Promise<ExportedFileDetailDto> {
  return apiRequest<ExportedFileDetailDto>(`/api/v1/exports/${exportId}/retry`, {
    method: 'POST',
  });
}

export async function downloadAuthorizedExportFile(exportId: string, fileName: string): Promise<void> {
  const session = getStoredSession();
  const headers: Record<string, string> = {};
  if (session?.accessToken) {
    headers.Authorization = `Bearer ${session.accessToken}`;
  }

  const resp = await fetch(`${getApiBaseUrl()}/api/v1/exports/${exportId}/download`, { headers });
  if (!resp.ok) {
    throw new Error(`Export download failed (${resp.status}).`);
  }
  const blob = await resp.blob();
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = fileName;
  document.body.appendChild(a);
  a.click();
  a.remove();
  URL.revokeObjectURL(url);
}
