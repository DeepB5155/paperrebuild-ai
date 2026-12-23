import { apiRequest } from './apiClient';
import type {
  CreatePageRequest,
  CreateProjectRequest,
  DocumentPage,
  PagedResult,
  ProjectDetail,
  ProjectListParams,
  ProjectSummaryStats,
  UpdatePageRequest,
  UpdateProjectRequest,
} from '../types/projects';

export function fetchProjectSummary(): Promise<ProjectSummaryStats> {
  return apiRequest<ProjectSummaryStats>('/api/v1/projects/summary');
}

export function fetchProjects(params: ProjectListParams = {}): Promise<PagedResult<ProjectDetail>> {
  const qs = new URLSearchParams();
  if (params.page) qs.set('page', String(params.page));
  if (params.pageSize) qs.set('pageSize', String(params.pageSize));
  if (params.sortBy) qs.set('sortBy', params.sortBy);
  if (params.sortDirection) qs.set('sortDirection', params.sortDirection);
  if (params.search?.trim()) qs.set('search', params.search.trim());
  if (params.status) qs.set('status', params.status);
  if (params.includeArchived) qs.set('includeArchived', 'true');

  const query = qs.toString();
  return apiRequest<PagedResult<ProjectDetail>>(`/api/v1/projects${query ? `?${query}` : ''}`);
}

export function fetchProjectById(projectId: string): Promise<ProjectDetail> {
  return apiRequest<ProjectDetail>(`/api/v1/projects/${projectId}`);
}

export function createProject(payload: CreateProjectRequest): Promise<ProjectDetail> {
  return apiRequest<ProjectDetail>('/api/v1/projects', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(payload),
  });
}

export function updateProject(projectId: string, payload: UpdateProjectRequest): Promise<ProjectDetail> {
  return apiRequest<ProjectDetail>(`/api/v1/projects/${projectId}`, {
    method: 'PATCH',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(payload),
  });
}

export function archiveProject(projectId: string): Promise<ProjectDetail> {
  return apiRequest<ProjectDetail>(`/api/v1/projects/${projectId}/archive`, { method: 'POST' });
}

export function unarchiveProject(projectId: string): Promise<ProjectDetail> {
  return apiRequest<ProjectDetail>(`/api/v1/projects/${projectId}/unarchive`, { method: 'POST' });
}

export function deleteProject(projectId: string): Promise<void> {
  return apiRequest<void>(`/api/v1/projects/${projectId}`, { method: 'DELETE' });
}

export function fetchProjectPages(projectId: string): Promise<DocumentPage[]> {
  return apiRequest<DocumentPage[]>(`/api/v1/projects/${projectId}/pages`);
}

export function createProjectPage(projectId: string, payload: CreatePageRequest): Promise<DocumentPage> {
  return apiRequest<DocumentPage>(`/api/v1/projects/${projectId}/pages`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(payload),
  });
}

export function updatePage(pageId: string, payload: UpdatePageRequest): Promise<DocumentPage> {
  return apiRequest<DocumentPage>(`/api/v1/pages/${pageId}`, {
    method: 'PATCH',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(payload),
  });
}

export function reorderProjectPages(projectId: string, orderedPageIds: string[]): Promise<DocumentPage[]> {
  return apiRequest<DocumentPage[]>(`/api/v1/projects/${projectId}/pages/reorder`, {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ orderedPageIds }),
  });
}

export function deletePage(pageId: string): Promise<void> {
  return apiRequest<void>(`/api/v1/pages/${pageId}`, { method: 'DELETE' });
}
