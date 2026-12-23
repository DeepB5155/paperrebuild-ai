import { apiRequest } from './apiClient';
import type { SystemStatusResponse } from '../types/system';

export function fetchSystemStatus(): Promise<SystemStatusResponse> {
  return apiRequest<SystemStatusResponse>('/api/v1/system/status');
}
