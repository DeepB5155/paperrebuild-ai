import { apiRequest, ApiClientError, getApiBaseUrl } from './apiClient';
import { getStoredSession } from './authStorage';
import type { PagedResult } from '../types/projects';
import type {
  BatchPreprocessResponse,
  BatchUploadResponse,
  SignedUrlResponse,
  UploadDto,
  UploadQualityReportDto,
  UploadType,
} from '../types/uploads';

export function fetchProjectUploads(
  projectId: string,
  params: { page?: number; pageSize?: number; pageId?: string; uploadType?: UploadType | '' } = {},
): Promise<PagedResult<UploadDto>> {
  const qs = new URLSearchParams();
  if (params.page) qs.set('page', String(params.page));
  if (params.pageSize) qs.set('pageSize', String(params.pageSize));
  if (params.pageId) qs.set('pageId', params.pageId);
  if (params.uploadType) qs.set('uploadType', params.uploadType);
  const query = qs.toString();
  return apiRequest<PagedResult<UploadDto>>(`/api/v1/projects/${projectId}/uploads${query ? `?${query}` : ''}`);
}

export function updateUpload(
  uploadId: string,
  payload: { pageId?: string | null; updatePageId?: boolean; uploadType?: UploadType },
): Promise<UploadDto> {
  return apiRequest<UploadDto>(`/api/v1/uploads/${uploadId}`, {
    method: 'PATCH',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(payload),
  });
}

export function replaceUpload(uploadId: string, file: File): Promise<UploadDto> {
  const form = new FormData();
  form.append('file', file);
  return apiRequest<UploadDto>(`/api/v1/uploads/${uploadId}/replace`, {
    method: 'POST',
    body: form,
  });
}

export function deleteUpload(uploadId: string): Promise<void> {
  return apiRequest<void>(`/api/v1/uploads/${uploadId}`, { method: 'DELETE' });
}

export function fetchUploadSignedUrl(uploadId: string): Promise<SignedUrlResponse> {
  return apiRequest<SignedUrlResponse>(`/api/v1/uploads/${uploadId}/signed-url`);
}

export async function fetchUploadPreviewUrl(uploadId: string, useThumbnail = false): Promise<string> {
  const session = getStoredSession();
  const path = useThumbnail
    ? `/api/v1/uploads/${uploadId}/thumbnail`
    : `/api/v1/uploads/${uploadId}/content?workingCopy=true`;
  const response = await fetch(`${getApiBaseUrl()}${path}`, {
    headers: session?.accessToken ? { Authorization: `Bearer ${session.accessToken}` } : undefined,
  });
  if (!response.ok) {
    throw new Error(`Preview load failed (${response.status})`);
  }
  const blob = await response.blob();
  return URL.createObjectURL(blob);
}

export function preprocessUpload(uploadId: string, force = false): Promise<UploadQualityReportDto> {
  return apiRequest<UploadQualityReportDto>(`/api/v1/uploads/${uploadId}/preprocess`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ force }),
  });
}

export function preprocessProject(projectId: string, force = false): Promise<BatchPreprocessResponse> {
  return apiRequest<BatchPreprocessResponse>(`/api/v1/projects/${projectId}/preprocess`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ force }),
  });
}

export function fetchUploadQualityReport(uploadId: string): Promise<UploadQualityReportDto> {
  return apiRequest<UploadQualityReportDto>(`/api/v1/uploads/${uploadId}/quality`);
}

export function uploadSingleFileWithProgress(
  projectId: string,
  file: File,
  options: {
    uploadType: UploadType;
    pageId?: string | null;
    idempotencyKey: string;
    allowDuplicates?: boolean;
  },
  callbacks: {
    signal?: AbortSignal;
    onProgress?: (percent: number) => void;
  } = {},
): Promise<BatchUploadResponse> {
  return new Promise((resolve, reject) => {
    const formData = new FormData();
    formData.append('files', file);
    formData.append('uploadType', options.uploadType);
    if (options.pageId) {
      formData.append('pageId', options.pageId);
    }
    formData.append('idempotencyKey', options.idempotencyKey);
    if (options.allowDuplicates) {
      formData.append('allowDuplicates', 'true');
    }

    const xhr = new XMLHttpRequest();
    xhr.open('POST', `${getApiBaseUrl()}/api/v1/projects/${projectId}/uploads`);
    xhr.setRequestHeader('Accept', 'application/json');

    const session = getStoredSession();
    if (session?.accessToken) {
      xhr.setRequestHeader('Authorization', `Bearer ${session.accessToken}`);
    }

    const onAbort = () => xhr.abort();
    if (callbacks.signal) {
      if (callbacks.signal.aborted) {
        reject(new DOMException('Upload cancelled', 'AbortError'));
        return;
      }
      callbacks.signal.addEventListener('abort', onAbort, { once: true });
    }

    xhr.upload.onprogress = (event) => {
      if (event.lengthComputable && callbacks.onProgress) {
        const pct = Math.min(100, Math.round((event.loaded / event.total) * 100));
        callbacks.onProgress(pct);
      }
    };

    xhr.onload = () => {
      callbacks.signal?.removeEventListener('abort', onAbort);
      try {
        const parsed = xhr.responseText ? JSON.parse(xhr.responseText) : {};
        if (xhr.status >= 200 && xhr.status < 300) {
          resolve(parsed as BatchUploadResponse);
        } else {
          reject(
            new ApiClientError(
              parsed.message || `Upload failed (${xhr.status})`,
              xhr.status,
              parsed.errorCode,
              parsed.correlationId,
            ),
          );
        }
      } catch {
        reject(new ApiClientError(`Upload failed (${xhr.status})`, xhr.status));
      }
    };

    xhr.onerror = () => {
      callbacks.signal?.removeEventListener('abort', onAbort);
      reject(new ApiClientError('Network error during upload.', 0));
    };

    xhr.onabort = () => {
      callbacks.signal?.removeEventListener('abort', onAbort);
      reject(new DOMException('Upload cancelled', 'AbortError'));
    };

    xhr.send(formData);
  });
}
